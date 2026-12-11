using System.Diagnostics;
using System.IO;
using System;
#if UNITY_EDITOR
using UnityEditor;
#endif

public static class StudyPdfImport
{
	private const string RenderPages = "import pymupdf as fitz; import pathlib, sys; doc = fitz.open(sys.argv[1]); assert doc.is_pdf and not doc.needs_pass and 0 < len(doc) <= 100, 'Expected an unlocked PDF of 1 to 100 pages'; out = pathlib.Path(sys.argv[2]); long_edge = 4096 if len(doc) <= 8 else 3072 if len(doc) <= 16 else 2048; [(lambda scale: page.get_pixmap(matrix=fitz.Matrix(scale, scale), alpha=False).save(out / ('page-%03d.png' % (i + 1))))(long_edge / max(page.rect.width, page.rect.height)) for i, page in enumerate(doc)]";

#if UNITY_EDITOR
	public static bool CanChooseFile => true;

	public static string ChooseFile(string title) => EditorUtility.OpenFilePanel(title, "", "pdf");
#else
	public static bool CanChooseFile => false;
	public static string ChooseFile(string title) => null;
#endif

	public static string[] Render(string pdf, string destination)
	{
		Directory.CreateDirectory(destination);
		RunPython("-c", "import pymupdf as fitz; import pathlib, sys; doc = fitz.open(sys.argv[1]); assert doc.is_pdf and not doc.needs_pass and 0 < len(doc) <= 100, 'Expected an unlocked PDF of 1 to 100 pages'; out = pathlib.Path(sys.argv[2]); long_edge = 4096 if len(doc) <= 8 else 3072 if len(doc) <= 16 else 2048; [(lambda scale: page.get_pixmap(matrix=fitz.Matrix(scale, scale), alpha=False).save(out / ('page-%03d.png' % (i + 1))))(long_edge / max(page.rect.width, page.rect.height)) for i, page in enumerate(doc)]", pdf, destination);
		string[] files = Directory.GetFiles(destination, "page-*.png");
		Array.Sort(files, StringComparer.Ordinal);
		if (files.Length == 0)
		{
			throw new InvalidOperationException("The PDF produced no pages.");
		}
		return files;
	}

	public static void RunPython(params string[] arguments)
	{
		string fileName = Environment.GetEnvironmentVariable("REHEAR_STUDY_PYTHON") ?? "python";
		ProcessStartInfo processStartInfo = new ProcessStartInfo(fileName)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardError = true
		};
		foreach (string item in arguments)
		{
			processStartInfo.ArgumentList.Add(item);
		}
		using Process process = Process.Start(processStartInfo);
		string message = process.StandardError.ReadToEnd();
		process.WaitForExit();
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException(message);
		}
	}
}
