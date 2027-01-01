// Hardware fingerprint that survives a Windows reinstall: the system UUID from
// the SMBIOS type 1 (System Information) structure, read straight from the
// firmware table so no extra package or WMI query is needed. Stored on the ERP
// peer as "smbios-<32 hex>" and only used to recognise this PC again after the
// registry MachineGuid has changed.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace BkCad.App.Erp;

internal static class HardwareFingerprint
{
    private const uint ProviderRsmb = 0x52534D42; // 'RSMB' (Raw SMBIOS)
    private const byte SystemInformationType = 1;
    private const byte EndOfTableType = 127;
    private const int MinType1Length = 24;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature, uint firmwareTableId,
        [Out] byte[]? buffer, uint bufferSize);

    public static string Current()
    {
        try
        {
            uint size = GetSystemFirmwareTable(ProviderRsmb, 0, null, 0);
            if (size == 0 || size > 16 * 1024 * 1024) return "";
            var buffer = new byte[size];
            uint written = GetSystemFirmwareTable(ProviderRsmb, 0, buffer, size);
            if (written == 0 || written > size) return "";
            return Parse(buffer.AsSpan(0, (int)written));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            AppLog.Warn("Hardware fingerprint: could not read the SMBIOS firmware table.", ex);
            return "";
        }
    }

    /// <summary>Extracts the hardware id from a raw SMBIOS table buffer (RawSMBIOSData); returns "" when absent.</summary>
    internal static string Parse(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 8) return "";
        int length = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(4, 4));
        if (length <= 0 || length > raw.Length - 8) return "";
        ReadOnlySpan<byte> table = raw.Slice(8, length);

        int offset = 0;
        while (offset + 4 <= table.Length)
        {
            byte type = table[offset];
            int formattedLength = table[offset + 1];
            if (formattedLength < 4 || offset + formattedLength > table.Length) return "";
            if (type == EndOfTableType) return "";
            if (type == SystemInformationType && formattedLength >= MinType1Length)
                return FormatUuid(table.Slice(offset + 8, 16));

            int next = offset + formattedLength;
            while (true)
            {
                if (next + 1 >= table.Length) return "";
                if (table[next] == 0 && table[next + 1] == 0)
                {
                    next += 2;
                    break;
                }
                next++;
            }
            offset = next;
        }
        return "";
    }

    private static string FormatUuid(ReadOnlySpan<byte> bytes)
    {
        bool allZero = true;
        bool allOnes = true;
        foreach (byte b in bytes)
        {
            if (b != 0) allZero = false;
            if (b != 0xFF) allOnes = false;
        }
        if (allZero || allOnes) return "";
        return "smbios-" + new Guid(bytes).ToString("N");
    }
}
