using System;
using System.Diagnostics;
using System.IO;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

public static class StudyPdfImport
{
    private const string RenderPages =
        "import pymupdf as fitz; import pathlib, sys; " +
        "doc = fitz.open(sys.argv[1]); " +
        "assert doc.is_pdf and not doc.needs_pass and 0 < len(doc) <= 100, 'Expected an unlocked PDF of 1 to 100 pages'; " +
        "out = pathlib.Path(sys.argv[2]); " +
        "[(lambda scale: page.get_pixmap(matrix=fitz.Matrix(scale, scale), alpha=False)" +
        ".save(out / ('page-%03d.png' % (i + 1))))(2048 / max(page.rect.width, page.rect.height)) " +
        "for i, page in enumerate(doc)]";

    public static bool CanChooseFile
    {
        get
        {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN
            return true;
#else
            return false;
#endif
        }
    }

    public static string ChooseFile(string title)
    {
#if UNITY_EDITOR
        return UnityEditor.EditorUtility.OpenFilePanel(title, "", "pdf");
#elif UNITY_STANDALONE_WIN
        const int capacity = 32768;
        const int explorer = 0x00080000, fileMustExist = 0x00001000;
        const int pathMustExist = 0x00000800, noChangeDirectory = 0x00000008;
        IntPtr buffer = Marshal.AllocHGlobal(capacity * sizeof(char));
        try
        {
            Marshal.WriteInt16(buffer, 0);
            var dialog = new OpenFileDialog
            {
                Size = Marshal.SizeOf<OpenFileDialog>(),
                Owner = GetActiveWindow(),
                Filter = "PDF (*.pdf)\0*.pdf\0\0",
                File = buffer,
                MaxFile = capacity,
                Title = title,
                Flags = explorer | fileMustExist | pathMustExist | noChangeDirectory
            };
            if (GetOpenFileName(ref dialog)) return Marshal.PtrToStringUni(buffer);
            var error = CommDlgExtendedError();
            if (error != 0) throw new InvalidOperationException($"PDF picker error: {error}");
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
#else
        return null;
#endif
    }

    public static string[] Render(string pdf, string destination)
    {
        Directory.CreateDirectory(destination);
        RunPython("-c", RenderPages, pdf, destination);
        var pages = Directory.GetFiles(destination, "page-*.png");
        Array.Sort(pages, StringComparer.Ordinal);
        if (pages.Length == 0) throw new InvalidOperationException("The PDF produced no pages.");
        return pages;
    }

    public static void RunPython(params string[] arguments)
    {
        var python = Environment.GetEnvironmentVariable("REHEAR_STUDY_PYTHON") ?? "python";
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException(error);
    }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileDialog
    {
        public int Size;
        public IntPtr Owner, Instance;
        public string Filter;
        public IntPtr CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public IntPtr File;
        public int MaxFile;
        public IntPtr FileTitle;
        public int MaxFileTitle;
        public string InitialDirectory, Title;
        public int Flags;
        public short FileOffset, FileExtension;
        public string DefaultExtension;
        public IntPtr CustomData, Hook, Template, Reserved;
        public int ReservedSize, ExtendedFlags;
    }

    [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileName(ref OpenFileDialog dialog);

    [DllImport("comdlg32.dll")]
    private static extern int CommDlgExtendedError();

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();
#endif
}
