using System.Text.Json;
using System.Text.RegularExpressions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 仓库内 <c>speechs/*/manifest.json</c> 与子进程源码、工程文件的一致性（05 §8 末段、C-12）。
/// **只比对不写回**：manifest 保持人工手写，可在 diff 里 review。
/// </summary>
[TestClass]
public sealed class ManifestConsistencyTests
{
    private static string SpeechsRoot => Path.Combine(RepoLayout.RootDirectory, "speechs");

    private static string[] ProviderDirectories() =>
        Directory.Exists(SpeechsRoot)
            ? Directory.GetDirectories(SpeechsRoot)
                .Where(dir => File.Exists(Path.Combine(dir, ProviderManifest.FileName)))
                .OrderBy(dir => dir, StringComparer.Ordinal)
                .ToArray()
            : [];

    [TestMethod]
    public void 每个供应商目录的id等于目录名()
    {
        var directories = ProviderDirectories();

        Assert.IsTrue(directories.Length > 0, "speechs/ 下应至少有一个供应商 manifest");

        foreach (var directory in directories)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            var id = document.RootElement.GetProperty("id").GetString();

            Assert.AreEqual(Path.GetFileName(directory), id, $"{directory} 的 id 必须等于目录名");
        }
    }

    [TestMethod]
    public void manifest的version与子进程工程一致()
    {
        foreach (var directory in ProviderDirectories())
        {
            var id = Path.GetFileName(directory);
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            var version = document.RootElement.GetProperty("version").GetString();

            var csproj = Path.Combine(
                RepoLayout.ProvidersDirectory,
                "Netor.Sayinput.Providers." + ToPascal(id),
                "Netor.Sayinput.Providers." + ToPascal(id) + ".csproj");

            Assert.IsTrue(File.Exists(csproj), $"找不到 {id} 的子进程工程：{csproj}");

            var match = Regex.Match(File.ReadAllText(csproj), @"<Version>\s*([^<]+?)\s*</Version>");
            Assert.IsTrue(match.Success, $"{csproj} 未声明 Version");

            Assert.AreEqual(match.Groups[1].Value, version, $"{id} 的 manifest.version 与 csproj 不一致");
        }
    }

    [TestMethod]
    public void manifest的每条runtimes入口首段等于rid()
    {
        foreach (var directory in ProviderDirectories())
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            var id = Path.GetFileName(directory);

            foreach (var runtime in document.RootElement.GetProperty("runtimes").EnumerateArray())
            {
                var rid = runtime.GetProperty("rid").GetString();
                var entry = runtime.GetProperty("entry").GetString();

                Assert.IsNotNull(rid);
                Assert.IsNotNull(entry);
                StringAssert.StartsWith(entry, rid + "/", $"{id} 的 entry 首段必须等于 rid");
            }
        }
    }

    [TestMethod]
    public void manifest声明的命令在子进程源码里有分支()
    {
        foreach (var directory in ProviderDirectories())
        {
            var id = Path.GetFileName(directory);
            var programPath = Path.Combine(
                RepoLayout.ProvidersDirectory,
                "Netor.Sayinput.Providers." + ToPascal(id),
                "Program.cs");

            Assert.IsTrue(File.Exists(programPath), $"找不到 {id} 的 Program.cs：{programPath}");

            var source = File.ReadAllText(programPath);

            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            if (!document.RootElement.TryGetProperty("commands", out var commands))
            {
                continue;
            }

            foreach (var command in commands.EnumerateArray())
            {
                var name = command.GetProperty("name").GetString();

                Assert.IsTrue(
                    source.Contains("\"" + name + "\"", StringComparison.Ordinal),
                    $"{id} 的 manifest 声明了命令 {name}，但子进程源码没有对应分支");
            }
        }
    }

    [TestMethod]
    public void manifest的partial取值合法()
    {
        foreach (var directory in ProviderDirectories())
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            // realtime 槽位无 partial 语义（契约 06）：无 partial 键时跳过该目录
            if (!document.RootElement.TryGetProperty("capabilities", out var capabilities)
                || !capabilities.TryGetProperty("partial", out var partialElement))
            {
                continue;
            }

            var partial = partialElement.GetString();

            Assert.IsTrue(
                Enum.TryParse<PartialMode>(partial, ignoreCase: true, out _),
                $"{Path.GetFileName(directory)} 的 partial={partial} 不在 snapshot/delta/none 之内");
        }
    }

    [TestMethod]
    public void manifest本身通过运行期校验器()
    {
        var validator = new ManifestValidator();
        var rid = ProviderRuntimeId.Current;
        var ids = ProviderDirectories()
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToArray();

        foreach (var directory in ProviderDirectories())
        {
            var id = Path.GetFileName(directory);
            var json = File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName));
            var descriptor = new ManifestReader(directory).Parse(json, directory).Descriptor;

            var request = new ManifestValidationRequest
            {
                DirectoryName = id,
                DirectoryPath = directory,
                CurrentRid = rid,
                ExistingIds = ids.Where(other => !string.Equals(other, id, StringComparison.Ordinal)).ToArray(),
                Descriptor = descriptor,
                ReadError = null,
                // 仓库内不存放二进制，跳过规则 13/14 的产物检查；发布脚本负责断言产物。
                SkipArtifactChecks = true,
            };

            var violations = validator.Validate(request);

            Assert.AreEqual(
                0,
                violations.Count,
                $"{id} 的 manifest 未通过校验：" + string.Join(" | ", violations.Select(v => v.ToString())));
        }
    }

    /// <summary>
    /// 可执行体文件名 = provider id 的段名（05 §3.2.1）：csproj 的 AssemblyName、manifest 的每一条 entry、
    /// 以及发布脚本的推导函数必须三者一致。任一处漂移都会让发布产物对不上 manifest 声明。
    /// </summary>
    [TestMethod]
    public void 可执行体文件名等于id的段名()
    {
        foreach (var directory in ProviderDirectories())
        {
            var id = Path.GetFileName(directory);
            var expectedBase = ToPascal(id);

            var csproj = Path.Combine(
                RepoLayout.ProvidersDirectory,
                "Netor.Sayinput.Providers." + expectedBase,
                "Netor.Sayinput.Providers." + expectedBase + ".csproj");
            Assert.IsTrue(File.Exists(csproj), $"找不到 {id} 的子进程工程：{csproj}");

            var assemblyName = Regex.Match(File.ReadAllText(csproj), @"<AssemblyName>\s*([^<]+?)\s*</AssemblyName>");
            Assert.IsTrue(assemblyName.Success, $"{csproj} 未声明 AssemblyName");
            Assert.AreEqual(
                expectedBase,
                assemblyName.Groups[1].Value,
                $"{id} 的 AssemblyName 必须等于段名 {expectedBase}，否则 publish 产出文件名与 manifest entry 对不上");

            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName)));
            foreach (var runtime in document.RootElement.GetProperty("runtimes").EnumerateArray())
            {
                var rid = runtime.GetProperty("rid").GetString();
                var entry = runtime.GetProperty("entry").GetString();
                var expectedEntry = rid + "/" + expectedBase + (rid!.StartsWith("win", StringComparison.Ordinal) ? ".exe" : string.Empty);

                Assert.AreEqual(expectedEntry, entry, $"{id} 的 entry 必须等于 {expectedEntry}");
            }
        }
    }

    /// <summary>发布脚本不得再把可执行体名写死为 provider：三个脚本都经同一个推导函数取名。</summary>
    [TestMethod]
    public void 发布脚本用段名推导可执行体文件名()
    {
        foreach (var name in new[] { "release.ps1", "dev-providers.ps1", "debug.ps1" })
        {
            var path = Path.Combine(RepoLayout.RootDirectory, "scripts", name);
            Assert.IsTrue(File.Exists(path), $"缺少脚本：{path}");

            var script = File.ReadAllText(path);
            StringAssert.Contains(script, "Get-ProviderExecutableName", $"{name} 必须调用 Get-ProviderExecutableName");
            Assert.IsFalse(
                script.Contains("'provider.exe'", StringComparison.Ordinal),
                $"{name} 不得把 provider.exe 写死为文件名");
        }
    }

    private static string ToPascal(string id) =>
        string.Concat(id.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
