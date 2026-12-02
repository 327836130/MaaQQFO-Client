using Iced.Intel;

namespace QQFO.X86Analysis;

public readonly record struct DecodedInstruction(int Offset, Instruction Instruction);

public static class InstructionCodec
{
    public static IReadOnlyList<DecodedInstruction> Decode(ReadOnlySpan<byte> bytes, uint address = 0)
    {
        if ((ulong)address + (uint)bytes.Length > 1UL << 32)
            throw new ArgumentOutOfRangeException(nameof(address));

        var reader = new ByteArrayCodeReader(bytes.ToArray());
        var decoder = Decoder.Create(32, reader, address);
        var instructions = new List<DecodedInstruction>();
        while (reader.CanReadByte)
        {
            var offset = reader.Position;
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid)
                throw new InvalidDataException($"Invalid x86 instruction at byte {offset}: {decoder.LastError}.");
            instructions.Add(new(offset, instruction));
        }
        return instructions;
    }

    public static byte[] Encode(Instruction instruction, uint address = 0)
    {
        var writer = new BufferWriter();
        var encoder = Encoder.Create(32, writer);
        if (!encoder.TryEncode(instruction, address, out var length, out var error))
            throw new InvalidDataException(error);
        if ((ulong)address + length > 1UL << 32)
            throw new ArgumentOutOfRangeException(nameof(address));
        return writer.Bytes.ToArray();
    }

    private sealed class BufferWriter : CodeWriter
    {
        internal List<byte> Bytes { get; } = [];
        public override void WriteByte(byte value) => Bytes.Add(value);
    }
}
