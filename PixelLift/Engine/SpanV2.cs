using System.IO.Compression;
using System.Text;

namespace PixelLift.Engine;

// Only the pinned NTIRE Team 22 checkpoint is supported. Never deserialize data.pkl.
// Layouts below describe the 26 raw FP32 storages in this exact archive.
internal static partial class SpanV2
{
    public const int Scale = 4;

    public static byte[] CreateGraph(byte[] checkpoint, int width, int height)
    {
        ModelStore.Verify(checkpoint);
        using var zip = new ZipArchive(new MemoryStream(checkpoint, writable: false));
        var graph = new Proto();
        graph.Text(2, "SPANV2_ESR");
        graph.Message(11, Port("rgb", width, height));
        graph.Message(12, Port("sr", width * Scale, height * Scale));

        string Weight(int index, params int[] shape)
        {
            var item = zip.GetEntry($"team55_spanv2_c2_simple/data/{index}");
            int bytes = shape.Aggregate(4, (n, d) => n * d);
            if (item?.Length != bytes) throw new InvalidDataException("模型张量尺寸错误。");
            byte[] raw = new byte[bytes];
            using (var entry = item.Open()) entry.ReadExactly(raw);

            // The 15 reparameterized 3x3 kernels have strides [9, 288, 3, 1].
            // Transpose IOHW to the contiguous OIHW required by ONNX Conv.
            if (index < 23 && shape is [32, int inputs, 3, 3])
            {
                var oihw = new byte[bytes];
                for (int i = 0; i < inputs; i++)
                    for (int o = 0; o < 32; o++)
                        Buffer.BlockCopy(raw, (i * 32 + o) * 36, oihw, (o * inputs + i) * 36, 36);
                raw = oihw;
            }

            string name = $"w{index}";
            var tensor = new Proto();
            foreach (int d in shape) tensor.Int(1, d);
            tensor.Int(2, 1); // TensorProto.FLOAT
            tensor.Text(8, name);
            tensor.Bytes(9, raw);
            graph.Message(5, tensor);
            return name;
        }

        string Op(string op, string output, string[] inputs, params Proto[] attributes)
        {
            var node = new Proto();
            foreach (var input in inputs) node.Text(1, input);
            node.Text(2, output);
            node.Text(3, output);
            node.Text(4, op);
            foreach (var attr in attributes) node.Message(5, attr);
            graph.Message(1, node);
            return output;
        }

        var pad = Attr("pads", 1, 1, 1, 1);
        string x = "rgb";
        int n = 0;
        for (int block = 1; block <= 5; block++)
        {
            string start = x;
            for (int layer = 1; layer <= 3; layer++)
            {
                string id = $"b{block}_{layer}";
                string kernel = Weight(n++, 32, x == "rgb" ? 3 : 32, 3, 3);
                x = Op("Conv", id, [x, kernel], pad);
                if (block == 1 || layer < 3) x = Op("Relu", id + "_relu", [x]);
            }
            if (block == 1) continue;
            string guide = Op("Conv", $"guide{block}", [x, Weight(n++, 32, 32, 1, 1), Weight(n++, 32)]);
            string sum = Op("Add", $"sum{block}", [start, x]);
            x = Op("Mul", $"gated{block}", [sum, guide]);
        }
        string near = Op("Conv", "near", ["rgb", Weight(23, 48, 1, 3, 3)], pad, Attr("group", 3));
        x = Op("Concat", "concat", [near, x], Attr("axis", 1));
        x = Op("Conv", "depthwise", [x, Weight(24, 80, 1, 3, 3)], pad, Attr("group", 80));
        x = Op("Conv", "pointwise", [x, Weight(25, 48, 80, 1, 1)]);
        var mode = new Proto();
        mode.Text(1, "mode");
        mode.Int(20, 3);
        mode.Text(4, "CRD"); // PyTorch PixelShuffle
        Op("DepthToSpace", "sr", [x], Attr("blocksize", Scale), mode);

        var model = new Proto();
        model.Int(1, 8); // IR version
        model.Text(2, "PixelLift");
        model.Message(7, graph);
        var opset = new Proto();
        opset.Int(2, 17);
        model.Message(8, opset);
        return model.ToArray();
    }

    private static Proto Port(string name, int width, int height)
    {
        var shape = new Proto();
        foreach (int d in new[] { 1, 3, height, width })
        {
            var dim = new Proto();
            dim.Int(1, d);
            shape.Message(1, dim);
        }
        var tensor = new Proto();
        tensor.Int(1, 1);
        tensor.Message(2, shape);
        var type = new Proto();
        type.Message(1, tensor);
        var port = new Proto();
        port.Text(1, name);
        port.Message(2, type);
        return port;
    }

    private static Proto Attr(string name, params int[] values)
    {
        var attr = new Proto();
        attr.Text(1, name);
        bool scalar = values.Length == 1;
        attr.Int(20, scalar ? 2 : 7); // AttributeProto.INT or INTS
        foreach (int value in values) attr.Int(scalar ? 3 : 8, value);
        return attr;
    }

    // Minimal encoder for the unsigned integers and length-delimited fields used
    // above. Field numbers follow https://github.com/onnx/onnx/blob/main/onnx/onnx.proto
    private sealed partial class Proto : MemoryStream
    {
        public void Text(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));
        public void Message(int field, Proto message) => Bytes(field, message.GetBuffer().AsSpan(0, (int)message.Length));

        public void Int(int field, int value)
        {
            Write7(field << 3);
            Write7(value);
        }

        public void Bytes(int field, ReadOnlySpan<byte> bytes)
        {
            Write7((field << 3) | 2);
            Write7(bytes.Length);
            Write(bytes);
        }

        private void Write7(int n)
        {
            while (n >= 128)
            {
                WriteByte((byte)((n & 127) | 128));
                n >>= 7;
            }
            WriteByte((byte)n);
        }
    }
}
