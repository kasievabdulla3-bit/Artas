using System.Runtime.InteropServices;
using Artas.Core.Errors;

namespace Artas.Infrastructure.Files;

internal static class FileHardLinkInspector
{
    public static bool HasMultipleNames(string fullPath)
    {
        if (OperatingSystem.IsWindows())
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
            WindowsFileInformation information;
            try
            {
                if (!GetFileInformationByHandle(stream.SafeFileHandle, out information))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Не удалось проверить hard-link имена файла; редактирование остановлено.", fullPath);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Не удалось проверить hard-link имена файла; редактирование остановлено.", fullPath, ex);
            }

            return information.NumberOfLinks > 1;
        }

        throw new ArtasException(ArtasErrorCode.InvalidInput, "На этой платформе нельзя проверить hard-link имена файла; редактирование остановлено.", fullPath);
    }


    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out WindowsFileInformation information);


    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
