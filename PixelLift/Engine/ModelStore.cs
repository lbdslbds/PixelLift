using System.Security.Cryptography;

namespace PixelLift.Engine;

internal sealed class ModelStore(string dataDirectory)
{
    public const string Source = "https://raw.githubusercontent.com/Amazingren/NTIRE2026_ESR/" +
        "4592ce6db68b395699f13e7e2a4e3baf317ef1c6/model_zoo/team22_spanv2_c2.pth";
    public const int FileSize = 565288;
    private const string Sha256 = "FCA2743272B8A7FB32931ED3287454173C7D209F204CB2F58084EE868414D371";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    public string FilePath { get; } = Path.Combine(dataDirectory, "Models", "team22_spanv2_c2.pth");

    public bool Installed
    {
        get
        {
            try { return File.Exists(FilePath) && ReadVerified().Length == FileSize; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public byte[] ReadVerified()
    {
        using var input = File.OpenRead(FilePath);
        if (input.Length != FileSize) throw InvalidModel();
        byte[] bytes = new byte[FileSize];
        input.ReadExactly(bytes);
        Verify(bytes);
        return bytes;
    }

    private static InvalidDataException InvalidModel() => new("模型不完整或校验失败，请在设置中重新下载。");

    internal static void Verify(byte[] bytes)
    {
        if (bytes.Length != FileSize || Convert.ToHexString(SHA256.HashData(bytes)) != Sha256)
            throw InvalidModel();
    }

    public async Task DownloadAsync(IProgress<int> progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var response = await Http.GetAsync(Source, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != FileSize)
            throw InvalidModel();

        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes = new byte[FileSize];
        int offset = 0;
        while (offset < FileSize)
        {
            int count = await input.ReadAsync(bytes.AsMemory(offset), timeout.Token).ConfigureAwait(false);
            if (count == 0) throw InvalidModel();
            offset += count;
            progress.Report(offset * 100 / FileSize);
        }
        if (await input.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false) != 0) throw InvalidModel();
        Verify(bytes);

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, timeout.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, FilePath, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
