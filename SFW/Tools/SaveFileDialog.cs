using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace SFW.Tools;

internal static partial class SaveFileDialog
{
    private const int SaveDialogBufferLength = 32768;
    private const int OfnOverwritePrompt = 0x2;
    private const int OfnNoChangeDirectory = 0x8;
    private const int OfnPathMustExist = 0x800;
    private const int OfnExplorer = 0x80000;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OpenFileName
    {
        public int StructSize;
        public nint Owner;
        public nint Instance;
        public char* Filter;
        public char* CustomFilter;
        public int MaxCustomFilter;
        public int FilterIndex;
        public char* File;
        public int MaxFile;
        public char* FileTitle;
        public int MaxFileTitle;
        public char* InitialDirectory;
        public char* Title;
        public int Flags;
        public short FileOffset;
        public short FileExtension;
        public char* DefaultExtension;
        public nint CustomData;
        public nint Hook;
        public char* TemplateName;
        public nint Reserved;
        public int ReservedFlags;
        public int FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetSaveFileName(OpenFileName* parameters);

    [LibraryImport("comdlg32.dll")]
    private static partial uint CommDlgExtendedError();

    internal static unsafe string? PickPath(Window owner, string name)
    {
        var buffer = new char[SaveDialogBufferLength];
        name.AsSpan(0, Math.Min(name.Length, SaveDialogBufferLength - 1)).CopyTo(buffer);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var initialDirectory = Directory.Exists(downloads) ? downloads : "";
        var filter = L.Get("AllFiles") + "\0*.*\0\0";
        fixed (char* file = buffer)
        fixed (char* filterText = filter)
        fixed (char* directory = initialDirectory)
        {
            var parameters = new OpenFileName
            {
                StructSize = sizeof(OpenFileName),
                Owner = WindowNative.GetWindowHandle(owner),
                Filter = filterText,
                FilterIndex = 1,
                File = file,
                MaxFile = SaveDialogBufferLength,
                InitialDirectory = initialDirectory.Length > 0 ? directory : null,
                Flags = OfnOverwritePrompt | OfnNoChangeDirectory | OfnPathMustExist | OfnExplorer,
            };
            if (GetSaveFileName(&parameters)) return new string(file);
            var error = CommDlgExtendedError();
            if (error != 0) throw new InvalidOperationException(L.Format("SaveDialogFailed", error));
            return null;
        }
    }
}
