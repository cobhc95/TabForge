using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TabForge;

// Owns: the two Windows links the pair-recovery test needs, made without privilege and without a helper process: a folder junction, and a
//   file reparse point with a private tag (a symbolic link needs Developer Mode or elevation).
// Does not own: the portable choice (SelfTestPairRecovery). Test fixtures only: private to the self-test, so no product code can call them.
// Tests: TestPairMarkerIsUntrusted.
public static partial class SelfTest
{
    /// <summary>Makes the new folder <paramref name="link"/> a junction to <paramref name="target"/>; false when it exists already or the system refused.</summary>
    private static bool TryCreateWindowsJunction(string link, string target)
    {
        try
        {
            if (Path.Exists(link)) return false;
            Directory.CreateDirectory(link);
            using var handle = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) { Directory.Delete(link); return false; }
            // REPARSE_DATA_BUFFER (mount point): tag, data length, reserved, substitute name offset and length, print name offset and length,
            // then the NT path and the plain path, each followed by a zero character.
            var print = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + Path.GetFullPath(target));
            var buffer = new byte[16 + substitute.Length + 2 + print.Length + 2];
            BitConverter.GetBytes(JunctionTag).CopyTo(buffer, 0);
            BitConverter.GetBytes((ushort)(buffer.Length - 8)).CopyTo(buffer, 4);
            BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
            BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
            BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
            substitute.CopyTo(buffer, 16);
            print.CopyTo(buffer, 16 + substitute.Length + 2);
            var ok = DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
            if (!ok) { handle.Dispose(); Directory.Delete(link); }
            return ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // swallow: no right to make it here; the caller reports it
    }

    /// <summary>Creates <paramref name="link"/> as an empty file carrying a private reparse tag; false when the system refused.</summary>
    private static bool TryCreateWindowsFileReparse(string link)
    {
        try
        {
            File.WriteAllBytes(link, Array.Empty<byte>());
            using var handle = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) { File.Delete(link); return false; }
            // REPARSE_GUID_DATA_BUFFER: tag, data length, reserved, GUID, data (none). Tag bit 31 clear: not a Microsoft tag.
            var buffer = new byte[24];
            BitConverter.GetBytes(PrivateTag).CopyTo(buffer, 0);
            Guid.NewGuid().ToByteArray().CopyTo(buffer, 8);
            var ok = DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
            if (!ok) { handle.Dispose(); File.Delete(link); }
            return ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // swallow: no right to make it here; the caller reports it
    }

    private const uint JunctionTag = 0xA000_0003;   // IO_REPARSE_TAG_MOUNT_POINT
    private const uint PrivateTag = 0x0000_0C0D;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;   // needed to open a folder
    private const uint FsctlSetReparsePoint = 0x000900A4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
