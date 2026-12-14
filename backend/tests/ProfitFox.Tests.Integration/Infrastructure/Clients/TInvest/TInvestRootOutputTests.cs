using System.Diagnostics;
using System.Text.Json;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change add-tinvest-accounts, task 1.2 (third round of the review, finding 5): a <c>*.cer</c> file of
///     <c>Infrastructure/Clients/TInvest/Certificates</c> goes to the build output and to the publish output of both the API
///     and the Worker, at the path <c>TInvestCertificates.RootFile</c> reads. Nothing is published and nothing is restored:
///     MSBuild is asked which files the two projects copy — its targets <c>GetCopyToOutputDirectoryItems</c> and
///     <c>GetCopyToPublishDirectoryItems</c>, which take the items of Infrastructure through its project reference — over a
///     copy of the project files with the dummy <c>Fixtures/TInvest/dummy-root.cer</c> (not a certificate) in the folder of
///     the root; the source folder of the repository never holds the dummy. The real file inside the two images is checked
///     by the owner after <c>docker build</c>. The item states its <c>Link</c> (fourth round): the path in the output is then
///     the same when the checkout is reached through a symbolic link, which the question asks too.
/// </summary>
/// <remarks>
///     The copy has the project files only — no sources — and the restore outputs (<c>obj/project.assets.json</c> and the
///     NuGet props and targets) of the build the tests run from, so MSBuild resolves the packages without NuGet and without
///     the network. Static web assets of the API are off for the question: their manifest is made by a build.
/// </remarks>
[NonParallelizable]
public sealed class TInvestRootOutputTests
{
    private const string Dummy = "dummy-root.cer";

    // The item of the project file of Infrastructure, with the path in the output it states (fourth round).
    private const string Item = """<None Include="Clients\TInvest\Certificates\*.cer" Link="Clients\TInvest\Certificates\%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest"/>""";

    private static readonly string[] Certificates = ["Clients", "TInvest", "Certificates"];
    private static readonly string[] Hosts = ["ProfitFox.Presentation", "ProfitFox.Worker"];
    private string _copy = null!;
    private string _link = null!;

    [SetUp]
    public void Copy()
    {
        string backend = Backend();
        string temp = WithoutLinks(Path.GetTempPath());
        string folderName = $"tinvest-output-{Guid.NewGuid():N}";
        _copy = Path.Combine(temp, folderName);
        _link = Path.Combine(temp, $"{folderName}-link");
        Directory.CreateDirectory(_copy);
        Directory.CreateSymbolicLink(_link, _copy);
        foreach (string file in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
        {
            File.Copy(Path.Combine(backend, file), Path.Combine(_copy, file));
        }

        foreach (string project in Directory.EnumerateDirectories(Path.Combine(backend, "src")))
        {
            string name = Path.GetFileName(project);
            string restored = Path.Combine(project, "obj");
            string to = Path.Combine(_copy, "src", name);
            Directory.CreateDirectory(Path.Combine(to, "obj"));
            File.Copy(Path.Combine(project, $"{name}.csproj"), Path.Combine(to, $"{name}.csproj"));
            Assert.That(File.Exists(Path.Combine(restored, "project.assets.json")), Is.True, $"{name} is not restored: build the solution before its tests");
            foreach (string file in Directory.EnumerateFiles(restored).Where(file => Path.GetFileName(file) is "project.assets.json" || file.EndsWith(".nuget.g.props", StringComparison.Ordinal) || file.EndsWith(".nuget.g.targets", StringComparison.Ordinal)))
            {
                File.Copy(file, Path.Combine(to, "obj", Path.GetFileName(file)));
            }
        }

        string folder = Path.Combine([_copy, "src", "ProfitFox.Infrastructure", .. Certificates]);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(backend, "tests", "ProfitFox.Tests.Integration", "Fixtures", "TInvest", Dummy), Path.Combine(folder, Dummy));
    }

    [TearDown]
    public void Remove()
    {
        Directory.Delete(_link);
        Directory.Delete(_copy, recursive: true);
    }

    // Fourth round: the target path is the one the item states, wherever the copy is reached from. Through a path with a
    // symbolic link in it — /var of the temporary folder of macOS is one, a checkout under a linked folder is another — MSBuild
    // compares the item, made full against the current directory the system gives without links, with the folder of the
    // project, which keeps the link; they differ, and an item without Link lands in the root of the output.
    [TestCase(false, TestName = "A cer file of the folder of the root is copied to the build and publish output of the API and the Worker")]
    [TestCase(true, TestName = "A cer file of the folder of the root is copied to the same path when the project is reached through a symbolic link")]
    public async Task A_cer_file_of_the_folder_of_the_root_is_copied_to_the_build_and_publish_output_of_the_API_and_the_Worker(bool throughLink)
    {
        string root = throughLink ? _link : _copy;
        string source = Path.Combine([root, "src", "ProfitFox.Infrastructure", .. Certificates, Dummy]);
        string target = string.Join('/', [.. Certificates, Dummy]);

        foreach (string host in Hosts)
        {
            (IReadOnlyList<CopiedItem> built, IReadOnlyList<CopiedItem> published) = await Copied(root, host);

            CopiedItem toOutput = built.Single(item => item.FullPath == source);
            CopiedItem toPublish = published.Single(item => item.FullPath == source);
            Assert.That((toOutput.TargetPath.Replace('\\', '/'), toOutput.Copy), Is.EqualTo((target, "PreserveNewest")), $"{host}: the build output");
            Assert.That((toPublish.TargetPath.Replace('\\', '/'), toPublish.Copy), Is.EqualTo((target, "PreserveNewest")), $"{host}: the publish output");
        }

        // The path of the output is the one the application reads.
        Assert.That(ProfitFox.Infrastructure.Clients.TInvest.TInvestCertificates.RootFile, Does.EndWith(Path.Combine([.. Certificates, "russian_trusted_root_ca.cer"])));
    }

    // Why the item states its Link: without it, the same question through the symbolic link gets the dummy in the root of the
    // output, where TInvestCertificates.RootFile never looks — the failure of this test on macOS before the fourth round.
    [Test]
    public async Task Without_the_Link_of_the_item_a_project_reached_through_a_symbolic_link_copies_the_file_to_the_root_of_the_output()
    {
        string project = Path.Combine(_copy, "src", "ProfitFox.Infrastructure", "ProfitFox.Infrastructure.csproj");
        string text = await File.ReadAllTextAsync(project);
        Assert.That(text, Does.Contain(Item), "the item of the project file of Infrastructure");
        await File.WriteAllTextAsync(project, text.Replace(Item, """<None Include="Clients\TInvest\Certificates\*.cer" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest"/>""", StringComparison.Ordinal));
        string source = Path.Combine([_link, "src", "ProfitFox.Infrastructure", .. Certificates, Dummy]);

        (IReadOnlyList<CopiedItem> built, IReadOnlyList<CopiedItem> published) = await Copied(_link, "ProfitFox.Worker");

        Assert.That(built.Single(item => item.FullPath == source).TargetPath, Is.EqualTo(Dummy));
        Assert.That(published.Single(item => item.FullPath == source).TargetPath, Is.EqualTo(Dummy));
    }

    // That the question above can tell «no»: without the item of the project file of Infrastructure nothing of the folder of
    // the root is copied anywhere.
    [Test]
    public async Task Without_the_item_of_the_project_file_no_cer_file_is_copied()
    {
        string project = Path.Combine(_copy, "src", "ProfitFox.Infrastructure", "ProfitFox.Infrastructure.csproj");
        string text = await File.ReadAllTextAsync(project);
        Assert.That(text, Does.Contain(Item), "the item of the project file of Infrastructure");
        await File.WriteAllTextAsync(project, text.Replace(Item, """<None Include="Clients\TInvest\Certificates\*.cer" Link="Clients\TInvest\Certificates\%(Filename)%(Extension)"/>""", StringComparison.Ordinal));

        (IReadOnlyList<CopiedItem> built, IReadOnlyList<CopiedItem> published) = await Copied(_copy, "ProfitFox.Worker");

        Assert.That(built.Concat(published).Select(item => item.FullPath), Has.None.EndsWith(".cer"));
        Assert.That(built, Is.Not.Empty, "the Worker still copies its own files");
    }

    // The cheap check of the build the tests run from: every *.cer file the source folder of the root has — none until the
    // owner puts the root there (task 1.2) — is in the output of the API, of the Worker and of these tests, byte for byte.
    [Test]
    public async Task Every_cer_file_of_the_source_folder_is_in_the_build_output_the_tests_run_from()
    {
        string backend = Backend();
        string folder = Path.Combine([backend, "src", "ProfitFox.Infrastructure", .. Certificates]);
        string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cer") : [];
        var output = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        string flavour = Path.Combine(output.Parent!.Name, output.Name);
        string[] outputs = [output.FullName, .. Hosts.Select(host => Path.Combine(backend, "src", host, "bin", flavour))];

        foreach (string file in files)
        {
            byte[] content = await File.ReadAllBytesAsync(file);
            foreach (string built in outputs)
            {
                string copied = Path.Combine([built, .. Certificates, Path.GetFileName(file)]);
                Assert.That(File.Exists(copied), Is.True, copied);
                Assert.That(await File.ReadAllBytesAsync(copied), Is.EqualTo(content), copied);
            }
        }

        await TestContext.Out.WriteLineAsync(files.Length == 0
            ? $"No *.cer file in {folder} yet: nothing to compare until the owner puts the root there (task 1.2)."
            : $"{files.Length} *.cer file(s) of {folder} are in {string.Join(", ", outputs)}.");
    }

    // The files MSBuild copies to the build output and to the publish output of a host, as its own targets tell them.
    private static async Task<(IReadOnlyList<CopiedItem> Built, IReadOnlyList<CopiedItem> Published)> Copied(string root, string host)
    {
        string answer = await MsBuild(
            Path.Combine(root, "src", host, $"{host}.csproj"),
            "-p:Configuration=Release",
            "-p:StaticWebAssetsEnabled=false",
            "-t:GetCopyToOutputDirectoryItems;GetCopyToPublishDirectoryItems",
            "-getItem:AllItemsFullPathWithTargetPath",
            "-getItem:AllPublishItemsFullPathWithTargetPath");
        using var json = JsonDocument.Parse(answer[answer.IndexOf('{', StringComparison.Ordinal)..]);
        JsonElement items = json.RootElement.GetProperty("Items");
        return (Items(items.GetProperty("AllItemsFullPathWithTargetPath"), "CopyToOutputDirectory"), Items(items.GetProperty("AllPublishItemsFullPathWithTargetPath"), "CopyToPublishDirectory"));

        static IReadOnlyList<CopiedItem> Items(JsonElement list, string copy)
        {
            return [.. list.EnumerateArray().Select(item => new CopiedItem(
                item.GetProperty("FullPath").GetString()!,
                item.TryGetProperty("TargetPath", out JsonElement target) ? target.GetString()! : "",
                item.TryGetProperty(copy, out JsonElement mode) ? mode.GetString()! : ""))];
        }
    }

    // The path with every symbolic link of it followed, so that the copy itself is reached by a path without one — /var of
    // macOS is /private/var.
    private static string WithoutLinks(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string resolved = Path.GetPathRoot(full)!;
        foreach (string part in full[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            if (new DirectoryInfo(resolved).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                resolved = target.FullName;
            }
        }

        return resolved;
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

    // `dotnet msbuild` in a process of its own, with no restore: the variables of MSBuild of the test run are not passed on.
    private static async Task<string> MsBuild(string project, params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string argument in (string[])["msbuild", project, "-nologo", "-nodeReuse:false", .. arguments])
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
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(limit.Token);
        Assert.That(process.ExitCode, Is.Zero, $"dotnet msbuild {Path.GetFileName(project)}:\n{await standard}\n{await errors}");
        return await standard;
    }

    private sealed record CopiedItem(string FullPath, string TargetPath, string Copy);
}
