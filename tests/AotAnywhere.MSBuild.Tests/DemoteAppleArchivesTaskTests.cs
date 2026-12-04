using System.Collections;
using AotAnywhere.Tasks;
using Microsoft.Build.Framework;
using TaskItem = Microsoft.Build.Utilities.TaskItem;
using static AotAnywhere.MSBuild.Tests.MachoArchiveDemoterTests;
using static AotAnywhere.MSBuild.Tests.MachoExportsDemoterTests;

namespace AotAnywhere.MSBuild.Tests;

// AotAnywhereDemoteAppleArchives runs inside the macOS link target, next to
// the zig invocation, so the Harness cannot reach it; these tests drive the
// task directly. They cover the link-line rewrite: which arguments are
// redirected, how the copies are quoted and named, and that the originals
// (in the NuGet cache, in real builds) are never touched.
public class DemoteAppleArchivesTaskTests
{
    sealed class StubEngine : IBuildEngine
    {
        public List<string> Errors { get; } = new();
        public bool ContinueOnError => false;
        public int LineNumberOfTaskNode => 0;
        public int ColumnNumberOfTaskNode => 0;
        public string ProjectFileOfTaskNode => "";
        public void LogErrorEvent(BuildErrorEventArgs e) => Errors.Add(e.Message ?? "");
        public void LogWarningEvent(BuildWarningEventArgs e) { }
        public void LogMessageEvent(BuildMessageEventArgs e) { }
        public void LogCustomEvent(CustomBuildEventArgs e) { }
        public bool BuildProjectFile(string projectFileName, string[] targetNames,
            IDictionary globalProperties, IDictionary targetOutputs) => throw new NotSupportedException();
    }

    // A scratch directory, deliberately with a space in its name so every
    // test also exercises quoting.
    static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aotanywhere demote " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string WriteArchive(string dir, string name, params Sym[] syms)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, BuildArchive(("x.o", BuildObject(syms))));
        return path;
    }

    static (bool Ok, string[] Args, StubEngine Engine) Run(string[] linkArgs, string[] archives,
        string outputDir, string exportsFile = "")
    {
        var engine = new StubEngine();
        var task = new AotAnywhereDemoteAppleArchives
        {
            BuildEngine = engine,
            LinkArgs = linkArgs.Select(a => (ITaskItem)new TaskItem(a)).ToArray(),
            Archives = archives.Select(a => (ITaskItem)new TaskItem(a)).ToArray(),
            ExportsFile = exportsFile,
            OutputDir = outputDir,
        };
        var ok = task.Execute();
        return (ok, task.RewrittenLinkArgs.Select(i => i.ItemSpec).ToArray(), engine);
    }

    static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    [Test]
    public async Task RedirectsDemotedArchivesToQuotedCopies()
    {
        var dir = NewTempDir();
        try
        {
            // The SDK puts @(NativeLibrary) on the line unquoted; a quoted
            // spelling must be matched as well.
            var native = WriteArchive(dir, "libSystem.Native.a", new Sym("_SystemNative_Read", NSect | NExt));
            var runtime = WriteArchive(dir, "libRuntime.WorkstationGC.a",
                new Sym("_DotNetRuntimeDebugHeader", NSect | NExt), new Sym("_RhpGcAlloc", NSect | NExt));
            var nativeBefore = File.ReadAllBytes(native);
            var exports = Path.Combine(dir, "Hello.exports");
            File.WriteAllLines(exports, new[] { "_DotNetRuntimeDebugHeader" });
            var outDir = Path.Combine(dir, "obj", "demoted");

            var (ok, args, engine) = Run(
                new[] { "\"/obj/Hello.o\"", native, $"\"{runtime}\"", "-lc++" },
                new[] { native, runtime },
                outDir, exports);

            await Assert.That(ok).IsTrue();
            await Assert.That(engine.Errors).IsEmpty();
            await Assert.That(args.Length).IsEqualTo(4);
            await Assert.That(args[0]).IsEqualTo("\"/obj/Hello.o\"");
            await Assert.That(args[3]).IsEqualTo("-lc++");

            // Both archives redirected into OutputDir, always quoted (the
            // path has a space), keeping their basenames for zig's ordering.
            foreach (var (arg, original) in new[] { (args[1], native), (args[2], runtime) })
            {
                await Assert.That(arg.StartsWith('"') && arg.EndsWith('"')).IsTrue();
                var copy = Unquote(arg);
                await Assert.That(copy.StartsWith(outDir, StringComparison.Ordinal)).IsTrue();
                await Assert.That(Path.GetFileName(copy)).IsEqualTo(Path.GetFileName(original));
                await Assert.That(File.Exists(copy)).IsTrue();
            }

            // The listed symbol stays external; the other is demoted.
            var runtimeCopy = File.ReadAllBytes(Unquote(args[2]));
            var at = Find(runtimeCopy, BuildObject(new Sym("_DotNetRuntimeDebugHeader", NSect | NExt),
                new Sym("_RhpGcAlloc", NSect | NExt)).AsSpan(0, 32).ToArray());
            await Assert.That(TypeAt(runtimeCopy, at, 0)).IsEqualTo((byte)(NSect | NExt));
            await Assert.That(TypeAt(runtimeCopy, at, 1)).IsEqualTo((byte)(NSect | NExt | NPext));

            // The original is never modified.
            await Assert.That(File.ReadAllBytes(native).SequenceEqual(nativeBefore)).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task LeavesArgsAloneWhenNothingToDemote()
    {
        var dir = NewTempDir();
        try
        {
            // Everything already listed, a non-archive .a, and an object
            // file: none of them gets a copy.
            var listed = WriteArchive(dir, "libz.a", new Sym("_kept", NSect | NExt));
            var notArchive = Path.Combine(dir, "libfake.a");
            File.WriteAllText(notArchive, "not an archive");
            var obj = Path.Combine(dir, "libbootstrapper.o");
            File.WriteAllBytes(obj, BuildObject(new Sym("_main", NSect | NExt)));
            var exports = Path.Combine(dir, "Hello.exports");
            File.WriteAllLines(exports, new[] { "_kept" });
            var linkArgs = new[] { listed, notArchive, obj };

            var (ok, args, _) = Run(linkArgs, linkArgs, Path.Combine(dir, "demoted"), exports);

            await Assert.That(ok).IsTrue();
            await Assert.That(args).IsEquivalentTo(linkArgs);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task ClearsStaleCopies()
    {
        var dir = NewTempDir();
        try
        {
            var outDir = Path.Combine(dir, "demoted");
            var stale = Path.Combine(outDir, "7", "libold.a");
            Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
            File.WriteAllText(stale, "left over from an earlier link");
            var lib = WriteArchive(dir, "libSystem.Native.a", new Sym("_SystemNative_Read", NSect | NExt));

            var (ok, args, _) = Run(new[] { lib }, new[] { lib }, outDir);

            await Assert.That(ok).IsTrue();
            await Assert.That(File.Exists(stale)).IsFalse();
            await Assert.That(File.Exists(Unquote(args[0]))).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task MalformedArchiveFailsTheBuild()
    {
        var dir = NewTempDir();
        try
        {
            var good = BuildArchive(("x.o", BuildObject(new Sym("_x", NSect | NExt))));
            var lib = Path.Combine(dir, "libbroken.a");
            File.WriteAllBytes(lib, good.AsSpan(0, good.Length - 10).ToArray());

            var (ok, _, engine) = Run(new[] { lib }, new[] { lib }, Path.Combine(dir, "demoted"));

            await Assert.That(ok).IsFalse();
            await Assert.That(engine.Errors.Single()).Contains("libbroken.a");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
