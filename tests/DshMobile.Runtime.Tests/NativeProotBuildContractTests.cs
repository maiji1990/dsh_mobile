#region

using System.Text.RegularExpressions;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     ADR-0014 source contract for the in-repo PRoot build (native/proot): every source is pinned (https + SHA-256 +
///     exact version, AGENTS.md rule 10), the PowerShell and bash scripts stay in step, the compiled-in version follows
///     the lock, and the MSBuild switch swaps exactly the four DSHBox files. The binaries themselves are checked by the
///     build scripts (NEEDED, exports, alignment, loader entry), not here.
/// </summary>
public partial class NativeProotBuildContractTests
{
    private static string ProotDir => Path.Combine(Repo.Root, "native", "proot");

    private static List<string[]> LockEntries()
    {
        return File.ReadAllLines(Path.Combine(ProotDir, "sources.lock"))
                   .Where(l => l.Length > 0 && !l.StartsWith('#'))
                   .Select(l => l.Split('|'))
                   .ToList();
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();

    [GeneratedRegex(@"^\d+(\.\d+)+$")]
    private static partial Regex ExactVersion();

    [Fact]
    public void SourcesLock_PinsEverySource()
    {
        var entries = LockEntries();
        Assert.Equal(["talloc", "libandroid-shmem", "proot"], entries.Select(e => e[0]));
        var proot = entries.Single(e => e[0] == "proot");
        Assert.Equal("5.1.107.105", proot[1]);
        Assert.Equal("d41ccba799f2998b19f13b89cf1bcc756cdd1f264f8d74f41fbf6bcf77990971", proot[3]);
        foreach (var e in entries)
        {
            Assert.Equal(6, e.Length);
            var (name, version, urls, sha, top, license) = (e[0], e[1], e[2], e[3], e[4], e[5]);
            Assert.Matches(ExactVersion(), version);
            // Upstream first, optionally followed by byte-identical mirrors; every one https and of this exact version.
            var list = urls.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.NotEmpty(list);
            foreach (var url in list)
            {
                Assert.StartsWith("https://", url, StringComparison.Ordinal);
                Assert.Contains(version, url, StringComparison.Ordinal);
            }

            Assert.Matches(Sha256(), sha);
            Assert.Equal($"{name}-{version}", top);
            Assert.False(string.IsNullOrWhiteSpace(license));
        }
    }

    [Fact]
    public void BuildScripts_AgreeWithEachOtherAndTheLock()
    {
        var ps = File.ReadAllText(Path.Combine(ProotDir, "build.ps1"));
        var sh = File.ReadAllText(Path.Combine(ProotDir, "build.sh"));
        var prootVersion = LockEntries().Single(e => e[0] == "proot")[1];
        string[] shared =
        [
            "27.0.12077973",
            $"-DVERSION=\"{prootVersion}\"",
            "-DARG_MAX=131072",
            "-DWITH_LIBANDROID_SHMEM",
            "-DPROOT_UNBUNDLE_LOADER=\"/data/data/com.termux/files/usr/libexec/proot\"",
            "-D_PATH_TMP=\"/data/data/com.termux/files/usr/tmp/\"",
            "compat/talloc", "termux-parity.h", "--version-script=exports.txt", "-fvisibility=hidden",
            "max-page-size=16384", "--rosegment", "-ltalloc", "-landroid-shmem", "-Wl,-rpath,$ORIGIN",
            "process_vm", "seccomp_filter", "pokedata_workaround", "talloc_lib_init", "SHA256SUMS",
            "GIT_CEILING_DIRECTORIES", "patches"
        ];
        foreach (var token in shared)
        {
            Assert.True(ps.Replace('\\', '/').Contains(token, StringComparison.Ordinal), $"build.ps1 lacks {token}");
            Assert.True(sh.Contains(token, StringComparison.Ordinal), $"build.sh lacks {token}");
        }

        Assert.Contains("$api = 24", ps, StringComparison.Ordinal);
        Assert.Contains("api=24", sh, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dshmobile-native")]
    [InlineData("proot")]
    public void BothNativeBuilds_UseTheRevisionCheckedToolchain(string component)
    {
        var directory = Path.Combine(Repo.Root, "native", component);
        var pin = Repo.Vectors("native-ndk.json").GetProperty("revision").GetString();
        var ps = File.ReadAllText(Path.Combine(directory, "build.ps1"));
        var sh = File.ReadAllText(Path.Combine(directory, "build.sh"));

        Assert.Equal("27.0.12077973", pin);
        Assert.Contains($"$ndkVersion = '{pin}'", ps);
        Assert.Contains("native/resolve-ndk.ps1') -Revision $ndkVersion", ps);
        Assert.Contains($"ndk_version={pin}", sh);
        Assert.Contains("native/resolve-ndk.sh\" \"$ndk_version\"", sh);
        Assert.DoesNotContain("$env:ANDROID_NDK_HOME", ps);
        Assert.DoesNotContain("${ANDROID_NDK_HOME", sh);
    }

    /// <summary>ADR-0014 / ADR-0018: the in-repo PRoot build is the only source of these libraries in the APK.</summary>
    [Fact]
    public void App_PackagesTheInRepoProotBuild()
    {
        var props = File.ReadAllText(Path.Combine(Repo.Root, "Directory.Build.props"));
        Assert.DoesNotContain("DshProotSource", props, StringComparison.Ordinal);
        var csproj = File.ReadAllText(Path.Combine(Repo.Root, "src", "DshMobile.Android", "DshMobile.Android.csproj"));
        Assert.Contains(@"<DshProotDir>$(NativeArtifactsDir)proot\</DshProotDir>", csproj, StringComparison.Ordinal);
        foreach (var abi in new[] { "arm64-v8a", "x86_64" })
            Assert.Contains($@"$(DshProotDir){abi}\*.so", csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("jniLibs", csproj, StringComparison.Ordinal);
    }

    /// <summary>ADR-0030：PRoot 补丁按编号有序存放，带 GPL 与 ADR 说明，避免无追踪改写上游源码。</summary>
    [Fact]
    public void ProotPatches_AreOrderedAndDocumented()
    {
        var patchDir = Path.Combine(ProotDir, "patches");
        var patches = Directory.GetFiles(patchDir, "*.patch").Select(Path.GetFileName).OrderBy
            (n => n, StringComparer.Ordinal).ToList();
        Assert.Equal
            (
             [
                 "01-statx-batch-exit.patch",
                 "03-canon-ro-prefix-cache.patch",
                 "04-canon-nearest-ancestor.patch"
             ], patches
            );
        foreach (var name in patches)
        {
            var text = File.ReadAllText(Path.Combine(patchDir, name!));
            Assert.Contains("ADR-0030", text, StringComparison.Ordinal);
            Assert.Contains("GPL-2.0-or-later", text, StringComparison.Ordinal);
            Assert.Contains("diff --git ", text, StringComparison.Ordinal);
        }
    }

    /// <summary>01 仅在原生 statx 成功时合并读取，不能移除退出停顿或跳过上游扩展及错误处理。</summary>
    [Fact]
    public void StatxBatchExitPatch_PreservesFallbackAndExtensionNotifications()
    {
        var text = File.ReadAllText(Path.Combine(ProotDir, "patches", "01-statx-batch-exit.patch"));
        var targets = text.Split('\n').Where(line => line.StartsWith("diff --git ", StringComparison.Ordinal));
        Assert.Equal("diff --git a/src/tracee/statx.c b/src/tracee/statx.c", Assert.Single(targets).TrimEnd());
        Assert.Contains("if (!from_sigsys)", text, StringComparison.Ordinal);
        Assert.Contains("result < 0 && result != -ENOSYS && result != -EPERM", text, StringComparison.Ordinal);
        Assert.Contains("kernel_succeeded = raw == 0", text, StringComparison.Ordinal);
        Assert.Contains("if (kernel_succeeded)", text, StringComparison.Ordinal);
        Assert.Contains("AT_EMPTY_PATH", text, StringComparison.Ordinal);
        Assert.Contains("process_vm_readv(tracee->pid, local, 3, remote, 3, 0)", text, StringComparison.Ordinal);
        Assert.Contains("n == (ssize_t) (guest_len + host_len + size)", text, StringComparison.Ordinal);
        Assert.Contains("memset(&state, 0, sizeof(state))", text, StringComparison.Ordinal);
        Assert.Contains("goto notify;", text, StringComparison.Ordinal);
        Assert.Contains("notify_extensions(tracee, STATX_SYSCALL", text, StringComparison.Ordinal);
        Assert.DoesNotContain("get_extension(", text, StringComparison.Ordinal);
    }

    /// <summary>5.1.107.105 支持 RESOLVE_IN_ROOT，局部根解析和合成的路径信息不能污染全局缓存。</summary>
    [Fact]
    public void RoPrefixCachePatch_IsolatesScopedRootsAndChecksActualLstatResults()
    {
        var text = File.ReadAllText(Path.Combine(ProotDir, "patches", "03-canon-ro-prefix-cache.patch"));

        Assert.Contains("root == NULL && tracee->glue_type == 0", text, StringComparison.Ordinal);
        Assert.Contains("access.lstat != NULL && S_ISDIR(statl.st_mode)", text, StringComparison.Ordinal);
        Assert.Contains("access.lstat != NULL && !S_ISLNK(statl.st_mode)", text, StringComparison.Ordinal);
        Assert.Contains("missing = errno == ENOENT", text, StringComparison.Ordinal);
        Assert.Contains("missing && ro_cache_caches_nonexist(", text, StringComparison.Ordinal);
    }

    /// <summary>ADR-0030：03 补丁的负缓存默认保持全局语义，并提供仅限严格只读前缀的白名单入口。</summary>
    [Fact]
    public void RoPrefixCachePatch_AllowsNegativeCachingOnlyForStrictReadonlyPrefixes()
    {
        var text = File.ReadAllText(Path.Combine(ProotDir, "patches", "03-canon-ro-prefix-cache.patch"));

        Assert.Contains("PROOT_RO_CACHE_NONEXIST_PREFIXES", text, StringComparison.Ordinal);
        Assert.Contains("ro_cache_nonexist_matches(", text, StringComparison.Ordinal);
        Assert.Contains("ro_cache_caches_nonexist(guest_path, guest_len)", text, StringComparison.Ordinal);
        // 向后兼容：PROOT_RO_CACHE_NONEXIST 未设/非 "0" 时仍对全部前缀生效；"0" 时才查询按前缀白名单。
        Assert.Contains("getenv(\"PROOT_RO_CACHE_NONEXIST\")", text, StringComparison.Ordinal);
        Assert.Contains("ro_cache_nonexist_state > 0", text, StringComparison.Ordinal);
    }

    /// <summary>ADR-0030：04 补丁只允许从已验证的 DIR 祖先起走，剩余段仍由原循环校验。</summary>
    [Fact]
    public void NearestAncestorPatch_SeedsOnlyFromCachedDirectories()
    {
        var text = File.ReadAllText(Path.Combine(ProotDir, "patches", "04-canon-nearest-ancestor.patch"));

        Assert.Contains("while (parent_len > 1)", text, StringComparison.Ordinal);
        Assert.Contains("parent_kind == RO_ENTRY_DIR", text, StringComparison.Ordinal);
        Assert.Contains("user_len < PATH_MAX && ro_cache_is_clean_absolute(user_path, lookup_len)", text, StringComparison.Ordinal);
        Assert.Contains("memcpy(guest_path, user_path, user_len + 1)", text, StringComparison.Ordinal);
        Assert.Contains("lookup_len != user_len", text, StringComparison.Ordinal);
        Assert.Contains("return -ENOTDIR;", text, StringComparison.Ordinal);
    }
}
