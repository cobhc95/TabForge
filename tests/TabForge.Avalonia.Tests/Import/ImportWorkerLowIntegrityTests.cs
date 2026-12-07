using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Windows import worker at Low integrity (owner decision 1, security review M1(b)), through the real TabForge.exe worker: its token is
//   Low, it cannot create a file in a Medium folder of the user profile, a PDF and a picture still import end to end, a failed Low start refuses
//   the file (never parsed in the app), and the worker's log lines reach the app, which writes them.
// Does not own: the worker transport, its job limits and the notice frames (TestGuitarProImportWorker, ImportSecurityReviewTests).
// Tests: ImportWorkerLowIntegrityTests (this file).
public sealed class ImportWorkerLowIntegrityTests : IDisposable
{
    private const int LowRid = 0x1000;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tf-low-worker-" + Guid.NewGuid().ToString("N"));

    public ImportWorkerLowIntegrityTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* swallow: best-effort cleanup of the test folder */ }
    }

    private static string Worker => Path.Combine(AppContext.BaseDirectory, "TabForge.exe");

    private string Pdf()
    {
        var path = Path.Combine(_folder, "synthetic.pdf");
        File.WriteAllBytes(path, SyntheticTabPdf.Write());
        return path;
    }

    [WindowsFact]
    public void TheStartedWorkerIsLowAndAPdfStillImports()
    {
        int? level = null;
        var song = ImportWorker.Import(Pdf(), new ImportWorkerOptions { ExecutablePath = Worker, Started = p => level = ImportWorker.IntegrityLevelOf(p) });
        Assert.Equal(LowRid, level);
        Assert.Equal("Synthetic Song", song.Title);
        Assert.Equal(2, Assert.Single(song.Tracks).Measures.Count);
    }

    [WindowsFact]
    public void APictureStillImportsThroughTheLowWorker()
    {
        var png = Path.Combine(_folder, "typed-tab.png");
        File.WriteAllBytes(png, PdfTextTabPictureTests.Picture(PdfTextTabPictureTests.Tab, 20f));
        int? level = null;
        var song = ImportWorker.Import(png, new ImportWorkerOptions { ExecutablePath = Worker, Started = p => level = ImportWorker.IntegrityLevelOf(p) });
        Assert.Equal(LowRid, level);
        Assert.Contains(Assert.Single(song.Tracks).Measures, m => m.Cells.Any(c => c.Notes.Count > 0));
    }

    [WindowsFact]
    public void TheWorkerCannotCreateAFileInAFolderOfTheUserProfile()
    {
        var pdf = Pdf();   // in the user's temp folder (Medium, like every folder of the profile)
        var notices = new List<string>();
        var song = ImportWorker.Import(pdf, new ImportWorkerOptions { ExecutablePath = Worker, TestWriteProbe = true }, notices);
        Assert.Contains(ImportWorker.ProbeDenied, notices);
        Assert.False(File.Exists(pdf + ".probe"));
        Assert.Equal("Synthetic Song", song.Title);
    }

    [WindowsFact]
    public void AFailedLowStartRefusesTheFileAndNothingParsesIt()
    {
        Process? started = null;
        Assert.Throws<ImportWorkerUnavailableException>(() =>
            ImportWorker.Import(Pdf(), new ImportWorkerOptions { ExecutablePath = Worker, TestFailLowStart = true, Started = p => started = p }));
        Assert.Null(started);
    }

    [WindowsFact]
    public void TheWorkersLogLinesAreSentToTheAppWhichWritesThem()
    {
        var broken = Path.Combine(_folder, "broken.gp5");
        var header = new byte[256];
        var signature = System.Text.Encoding.ASCII.GetBytes("FICHIER GUITAR PRO v9.99");
        header[0] = (byte)signature.Length;
        signature.CopyTo(header, 1);
        File.WriteAllBytes(broken, header);
        var lines = new List<(string Area, string Line, bool Error)>();
        var options = new ImportWorkerOptions { ExecutablePath = Worker, WorkerLog = (area, line, error) => { lock (lines) lines.Add((area, line, error)); } };
        Assert.Throws<InvalidDataException>(() => ImportWorker.Import(broken, options));
        Assert.Contains(lines, l => l.Area == "import" && l.Error && l.Line.StartsWith("import worker: damage notice: ", StringComparison.Ordinal));
    }
}
