using MonRaido.Core.Models;

namespace MonRaido.Unity.Scanning;

public static class PeArchitectureReader
{
    private const ushort PeMachineI386 = 0x014C;
    private const ushort PeMachineAmd64 = 0x8664;

    public static CpuArchitecture Read(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return CpuArchitecture.Unknown;
        }

        try
        {
            using var stream = File.OpenRead(executablePath);
            using var reader = new BinaryReader(stream);

            if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) // "MZ"
            {
                return CpuArchitecture.Unknown;
            }

            stream.Seek(0x3C, SeekOrigin.Begin);
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset + 6 > stream.Length)
            {
                return CpuArchitecture.Unknown;
            }

            stream.Seek(peOffset, SeekOrigin.Begin);
            if (reader.ReadUInt32() != 0x00004550) // "PE\0\0"
            {
                return CpuArchitecture.Unknown;
            }

            var machine = reader.ReadUInt16();
            return machine switch
            {
                PeMachineI386 => CpuArchitecture.X86,
                PeMachineAmd64 => CpuArchitecture.X64,
                _ => CpuArchitecture.Unknown
            };
        }
        catch
        {
            return CpuArchitecture.Unknown;
        }
    }
}
