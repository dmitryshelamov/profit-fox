using System.Diagnostics;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change add-tinvest-accounts, second round of the review, finding 2 (task 1.2): a <c>*.cer</c> file of
///     <c>Infrastructure/Clients/TInvest/Certificates</c> reaches the build output and the publish output of both the API and
///     the Worker, at the path <c>TInvestCertificates.RootFile</c> reads. The sources of the backend are copied to a folder of
///     the test with the dummy <c>Fixtures/TInvest/dummy-root.cer</c> — not a certificate — in that folder, and the two
///     projects are published there as the Dockerfiles publish them: the source folder of the repository never holds the
///     dummy.
/// </summary>
[NonParallelizable]
public sealed class TInvestRootOutputTests
{
    private const string Dummy = "dummy-root.cer";
    private static readonly string[] Certificates = ["Clients", "TInvest", "Certificates"];
    private string _copy = null!;

    [SetUp]
    public void Copy()
    {
        string backend = Backend();
        _copy = Path.Combine(Path.GetTempPath(), $"tinvest-output-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_copy);
        foreach (string file in new[] { ".globalconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
        {
            File.Copy(Path.Combine(backend, file), Path.Combine(_copy, file));
        }

        if (File.Exists(Path.Combine(backend, "..", ".editorconfig")))
        {
            File.Copy(Path.Combine(backend, "..", ".editorconfig"), Path.Combine(_copy, ".editorconfig"));
        }

        CopySources(Path.Combine(backend, "src"), Path.Combine(_copy, "src"));
        string folder = Path.Combine([_copy, "src", "ProfitFox.Infrastructure", .. Certificates]);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(backend, "tests", "ProfitFox.Tests.Integration", "Fixtures", "TInvest", Dummy), Path.Combine(folder, Dummy));
    }

    [TearDown]
    public void Remove()
    {
        Directory.Delete(_copy, recursive: true);
    }

    [Test]
    public async Task A_cer_file_of_the_folder_of_the_root_reaches_the_build_and_publish_output_of_the_API_and_the_Worker()
    {
        byte[] dummy = await File.ReadAllBytesAsync(Path.Combine(Backend(), "tests", "ProfitFox.Tests.Integration", "Fixtures", "TInvest", Dummy));

        foreach (string project in new[] { "ProfitFox.Presentation", "ProfitFox.Worker" })
        {
            string published = Path.Combine(_copy, "out", project);
            await Publish(Path.Combine(_copy, "src", project, $"{project}.csproj"), published);

            string built = Path.Combine(_copy, "src", project, "bin", "Release", "net10.0");
            foreach (string output in new[] { built, published })
            {
                string file = Path.Combine([output, .. Certificates, Dummy]);
                Assert.That(File.Exists(file), Is.True, $"{project}: {file}");
                Assert.That(await File.ReadAllBytesAsync(file), Is.EqualTo(dummy), file);
            }
        }
    }

    // The backend folder of the repository: the one with ProfitFox.slnx above the folder of the tests.
    private static string Backend()
    {
        for (var folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); folder is not null; folder = folder.Parent!)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ProfitFox.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("The folder of ProfitFox.slnx is not above the folder of the tests.");
    }

    private static void CopySources(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (string folder in Directory.EnumerateDirectories(from))
        {
            string name = Path.GetFileName(folder);
            if (name is not ("bin" or "obj"))
            {
                CopySources(folder, Path.Combine(to, name));
            }
        }
    }

    // `dotnet publish` as the Dockerfiles run it, in a process of its own: the variables of MSBuild of the test run are not
    // passed on, so the publish is that of a fresh shell.
    private static async Task Publish(string project, string output)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string argument in new[] { "publish", project, "--configuration", "Release", "--output", output, "-nodeReuse:false", "-p:UseSharedCompilation=false" })
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string variable in start.Environment.Keys.Where(key => key.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) || key.StartsWith("VSTEST", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(variable);
        }

        using Process process = Process.Start(start)!;
        Task<string> standard = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await process.WaitForExitAsync(limit.Token);
        Assert.That(process.ExitCode, Is.Zero, $"dotnet publish {Path.GetFileName(project)}:\n{await standard}\n{await errors}");
    }
}
