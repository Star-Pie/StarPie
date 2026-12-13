using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using StarPie.Plugin;

namespace WinPieGestures.Plugins;

/// <summary>StarPie 官方模块仓库的 catalog 条目。</summary>
internal sealed class OfficialPluginCatalog
{
    public int SchemaVersion { get; set; }
    public string CatalogVersion { get; set; } = "";
    public string ReleaseTag { get; set; } = "";
    public string ReleaseChannel { get; set; } = "";
    public string SdkApiVersion { get; set; } = "";
    public string MinimumHostVersion { get; set; } = "";
    public DateTimeOffset GeneratedAt { get; set; }
    public List<OfficialPluginCatalogEntry> Modules { get; set; } = new();
}

internal sealed class OfficialPluginCatalogEntry
{
    public string Id { get; set; } = "";
    public List<OfficialPluginModule> Versions { get; set; } = new();
}

/// <summary>一个不可变发布版本的元数据。ID 由所属目录项赋值，不重复序列化。</summary>
internal sealed class OfficialPluginModule
{
    [JsonIgnore]
    public string Id { get; set; } = "";
    [JsonIgnore]
    internal string? PreferredCatalogSource { get; set; }
    [JsonIgnore]
    internal bool UsePublicAtomGitAssets { get; set; }
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string ReleaseTag { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string PackageUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string ApiVersion { get; set; } = "";
    public string TargetFramework { get; set; } = "";
    public string Runtime { get; set; } = PluginRuntimeTypes.Assembly;
    public string MinHostVersion { get; set; } = "";
    public string? MaxHostVersion { get; set; }
    public List<string> Capabilities { get; set; } = new();
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string? Homepage { get; set; }
    public string License { get; set; } = "";
    public string? Icon { get; set; }
    public List<string> Tags { get; set; } = new();
    public List<OfficialPluginFeature> Features { get; set; } = new();
}

internal sealed class OfficialPluginFeature
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string? IconKey { get; set; }
}

internal sealed class OfficialPluginCatalogCache
{
    public int CacheVersion { get; set; } = 1;
    public DateTimeOffset CachedAt { get; set; }
    public OfficialPluginCatalog Catalog { get; set; } = new();
}

internal sealed class OfficialPluginInstallResult
{
    public bool RestartSuggested { get; init; }
    public bool Success { get; init; }
    public string PluginId { get; init; } = "";
    public string Error { get; init; } = "";
    public bool Enabled { get; init; }
    public bool IsNetworkError { get; init; }
    public bool Cancelled { get; init; }

    internal static OfficialPluginInstallResult FromInstallResult(PluginInstallResult result) => new()
    {
        Success = result.Success, PluginId = result.PluginId, Error = result.Error,
        Enabled = result.Enabled, RestartSuggested = result.RestartSuggested,
        IsNetworkError = false,
    };
}

/// <summary>
/// 官方插件在线目录与 .spkg 下载器。
/// <para>下载只在插件管理页显式触发，绝不进入鼠标钩子或动作执行热路径。</para>
/// </summary>
internal static partial class OfficialPluginClient
{
    internal const string RepositoryUrl = "https://github.com/Star-Pie/StarPie-Official-Plugins";
    internal const string ReleasesFeedUrl = RepositoryUrl + "/releases.atom";
    private const long MaxPackageSize = 100L * 1024L * 1024L;

    internal static HttpMessageHandler? HttpHandlerOverrideForTesting { get; set; }
    internal static TimeSpan? ResponseHeaderTimeoutOverrideForTesting { get; set; }
    internal static TimeSpan? DownloadTimeoutOverrideForTesting { get; set; }
    internal static TimeSpan? CatalogTimeoutOverrideForTesting { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("StarPie/1.8 official-plugin-client");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/atom+xml");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static HttpClient GetHttpClient()
    {
        var customHandler = HttpHandlerOverrideForTesting;
        if (customHandler != null)
        {
            var client = new HttpClient(customHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(45) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("StarPie/1.8 official-plugin-client");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/atom+xml");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return client;
        }
        return Http;
    }

    public static Task<OfficialPluginCatalog> FetchCatalogAsync(CancellationToken cancellationToken = default)
        => FetchCatalogAsync(downloadOptions: null, cancellationToken);

    public static async Task<OfficialPluginCatalog> FetchCatalogAsync(
        OfficialPluginDownloadOptions? downloadOptions,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        OfficialPluginCatalog catalog;
        if (downloadOptions?.Channel == OfficialPluginDownloadOptions.ChannelAuto)
        {
            var probes = await CompareCatalogsAsync(cancellationToken).ConfigureAwait(false);
            var chosen = probes.Where(r => r.Value != null)
                .OrderByDescending(r => r.Value!.GeneratedAt)
                .ThenBy(r => r.Measurement.Milliseconds).FirstOrDefault()
                ?? throw new HttpRequestException(I18n.T("SourceProbeUnavailable"));
            catalog = chosen.Value!;
            foreach (var module in catalog.Modules.SelectMany(entry => entry.Versions))
                module.PreferredCatalogSource = chosen.Measurement.Source;
        }
        else catalog = await ReadCatalogAsync(downloadOptions, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // 下载成功后写入本地缓存。缓存失败不应把成功的目录刷新误报成失败。
        try
        {
            SaveCachedCatalog(catalog);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarn($"[plugin] 保存官方插件目录缓存失败：{ex.Message}");
        }

        return catalog;
    }

    internal static async Task<SourceMeasurement[]> ProbeCatalogSourcesAsync(CancellationToken token) =>
        (await CompareCatalogsAsync(token).ConfigureAwait(false)).Select(result => result.Measurement).ToArray();

    private static Task<SourceResponse<OfficialPluginCatalog>[]> CompareCatalogsAsync(CancellationToken token, IReadOnlyList<string>? channels = null) =>
        MirrorSourceProbe.CompareAsync(channels ?? OfficialPluginDownloadOptions.FixedChannels, async (source, ct) =>
        {
            var catalog = await ReadCatalogAsync(new OfficialPluginDownloadOptions(source), ct).ConfigureAwait(false);
            if (!catalog.Modules.SelectMany(entry => entry.Versions).Any(module => OfficialPluginVersionSelector.Evaluate(module).IsCompatible))
                throw new InvalidDataException("No compatible official modules.");
            return catalog;
        }, token);

    private static async Task<IReadOnlyList<string>> ReadGitReleaseTagsAsync(bool atomGit, OfficialPluginDownloadOptions? options, CancellationToken token)
    {
        string repository = atomGit ? AtomGitRepositoryUrl : RepositoryUrl;
        var tags = await MirrorGitTags.ReadAsync(atomGit ? SendAtomGitAsync : (url, ct) =>
            GetHttpClient().GetAsync(options!.GetProxiedUrl(url), HttpCompletionOption.ResponseHeadersRead, ct), repository, token).ConfigureAwait(false);
        // Official plugin tags carry the publication date and sequence. Only a matching
        // downloadable v2 catalog makes a tag a published release.
        return tags.Where(tag => tag.StartsWith("modules-", StringComparison.Ordinal) && Version.TryParse(tag.AsSpan(8), out _))
            .OrderByDescending(tag => Version.Parse(tag.AsSpan(8))).Take(OfficialPluginReleaseDiscovery.MaxCandidates).ToArray();
    }

    private static async Task<OfficialPluginCatalog> ReadCatalogAsync(OfficialPluginDownloadOptions? downloadOptions, CancellationToken cancellationToken)
    {
        TimeSpan timeout = CatalogTimeoutOverrideForTesting ?? TimeSpan.FromSeconds(30);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeout);
        CancellationToken effectiveToken = linkedCts.Token;

        IReadOnlyList<string> candidateTags;
        IReadOnlyList<OfficialPluginMirrorRelease>? mirrorReleases = null;
        bool atomGit = downloadOptions?.Channel == OfficialPluginDownloadOptions.ChannelAtomGit;
        try
        {
            if (atomGit)
            {
                try
                {
                    mirrorReleases = await FetchAtomGitPluginReleasesAsync(effectiveToken).ConfigureAwait(false);
                    candidateTags = mirrorReleases.Select(item => item.Tag).Take(OfficialPluginReleaseDiscovery.MaxCandidates).ToArray();
                }
                catch (Exception ex) when (!effectiveToken.IsCancellationRequested && ApiUnavailable(ex))
                {
                    candidateTags = await ReadGitReleaseTagsAsync(true, null, effectiveToken).ConfigureAwait(false);
                }
            }
            else if (downloadOptions?.Channel == OfficialPluginDownloadOptions.ChannelGhFast)
                candidateTags = await ReadGitReleaseTagsAsync(false, downloadOptions, effectiveToken).ConfigureAwait(false);
            else
            {
                Func<string, string>? transport = downloadOptions == null ? null : downloadOptions.GetProxiedUrl;
                candidateTags = await OfficialPluginReleaseDiscovery.DiscoverCandidateTagsAsync(GetHttpClient(), effectiveToken, transport).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException(I18n.T("OfficialPluginTimeoutAtom"), ex);
        }

        if (candidateTags == null || candidateTags.Count == 0)
        {
            if (atomGit) throw new InvalidDataException(I18n.T("OfficialPluginAtomGitUnavailable"));
            throw new InvalidDataException("官方插件仓库尚未发布可用模块 catalog。");
        }

        OfficialPluginCatalog? catalog = null;
        InvalidDataException? lastSchemaError = null;

        foreach (string releaseTag in candidateTags)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string catalogText;
            string catalogUrl = $"{RepositoryUrl}/releases/download/{Uri.EscapeDataString(releaseTag)}/module-catalog.json";
            string transportCatalogUrl = atomGit ? mirrorReleases?.Single(item => item.Tag == releaseTag).Assets["module-catalog.json"] ?? PublicAtomGitAssetUrl(releaseTag, "module-catalog.json")
                : downloadOptions?.GetProxiedUrl(catalogUrl) ?? catalogUrl;

            try
            {
                if (atomGit) catalogText = await ReadAtomGitJsonAsync(transportCatalogUrl, effectiveToken).ConfigureAwait(false);
                else
                {
                    using var response = await GetHttpClient().GetAsync(transportCatalogUrl, HttpCompletionOption.ResponseHeadersRead, effectiveToken).ConfigureAwait(false);
                    catalogText = await ReadCatalogTextAsync(response, effectiveToken).ConfigureAwait(false);
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
            {
                continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                throw new TimeoutException(I18n.T("OfficialPluginTimeoutCatalog"), ex);
            }

            OfficialPluginCatalog? parsedCatalog = JsonSerializer.Deserialize<OfficialPluginCatalog>(catalogText, JsonOptions);
            if (parsedCatalog == null)
            {
                throw new InvalidDataException("官方插件 catalog 为空。");
            }

            if (parsedCatalog.SchemaVersion != 2)
            {
                AppLogger.LogInfo($"[plugin] 候选发布 {releaseTag} 的 catalog schemaVersion 为 {parsedCatalog.SchemaVersion} (非 v2)，尝试检查其他候选发布...");
                lastSchemaError = new InvalidDataException("不支持的官方插件 catalog 版本；需要 catalog v2。请手动刷新目录。");
                continue;
            }

            ValidateCatalog(parsedCatalog);
            if (!string.Equals(parsedCatalog.ReleaseTag, releaseTag, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"官方 catalog 的 releaseTag 与发布标签不一致：{parsedCatalog.ReleaseTag} / {releaseTag}。");
            }

            // Older interrupted synchronizations may already expose a catalog.
            // Do not replace the local cache until its new packages are visible.
            if (mirrorReleases != null && parsedCatalog.Modules.SelectMany(item => item.Versions)
                .Where(item => item.ReleaseTag == releaseTag)
                .Any(item => !mirrorReleases!.Single(release => release.Tag == releaseTag).Assets.ContainsKey(item.AssetName)))
            {
                lastSchemaError = new InvalidDataException(I18n.T("OfficialPluginAtomGitUnavailable"));
                continue;
            }

            if (atomGit && mirrorReleases == null)
            {
                var modules = parsedCatalog.Modules.SelectMany(entry => entry.Versions).ToList();
                bool complete = true;
                foreach (var module in modules.Where(m => m.ReleaseTag == releaseTag))
                {
                    if (await IsPublicArchiveAvailableAsync(module, effectiveToken).ConfigureAwait(false)) continue;
                    complete = false;
                    break;
                }
                if (!complete) { lastSchemaError = new InvalidDataException(I18n.T("OfficialPluginAtomGitUnavailable")); continue; }
                foreach (var module in modules) module.UsePublicAtomGitAssets = true;
            }
            catalog = parsedCatalog;
            break;
        }

        if (catalog == null)
        {
            if (lastSchemaError != null)
            {
                throw lastSchemaError;
            }
            throw new InvalidDataException("官方插件仓库尚未发布可用的 v2 模块 catalog。");
        }

        return catalog;
    }

    public static bool TryLoadCachedCatalog(
        out OfficialPluginCatalog catalog,
        out DateTimeOffset cachedAt,
        out string error)
    {
        catalog = null!;
        cachedAt = default;
        error = "";

        string path = PluginPaths.OfficialCatalogCacheFile;
        if (!File.Exists(path)) return false;

        try
        {
            OfficialPluginCatalogCache? cache = JsonSerializer.Deserialize<OfficialPluginCatalogCache>(
                File.ReadAllText(path), JsonOptions);
            if (cache?.Catalog == null)
            {
                error = "官方插件目录缓存为空。";
                return false;
            }
            if (cache.CacheVersion != 1)
            {
                error = "官方插件目录缓存版本不受支持。";
                return false;
            }

            ValidateCatalog(cache.Catalog);
            catalog = cache.Catalog;
            cachedAt = cache.CachedAt == default
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(path))
                : cache.CachedAt;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static DateTimeOffset? GetCachedCatalogTimestamp()
    {
        try
        {
            string path = PluginPaths.OfficialCatalogCacheFile;
            return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveCachedCatalog(OfficialPluginCatalog catalog)
    {
        Directory.CreateDirectory(PluginPaths.Root);
        string target = PluginPaths.OfficialCatalogCacheFile;
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var cache = new OfficialPluginCatalogCache
        {
            CacheVersion = 1,
            CachedAt = DateTimeOffset.Now,
            Catalog = catalog,
        };

        try
        {
            string json = JsonSerializer.Serialize(cache, JsonOptions);
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch
            {
            }
        }
    }

    private static Task<string> FetchLatestReleaseTagAsync(CancellationToken cancellationToken)
        => FetchLatestReleaseTagAsync(ReleasesFeedUrl, cancellationToken);

    private static async Task<string> FetchLatestReleaseTagAsync(string feedUrl, CancellationToken cancellationToken)
    {
        var candidates = await OfficialPluginReleaseDiscovery.DiscoverCandidateTagsAsync(GetHttpClient(), cancellationToken).ConfigureAwait(false);
        if (candidates.Count > 0) return candidates[0];
        throw new InvalidDataException("官方插件仓库尚未发布可用模块 catalog。");
    }

    public static Task<OfficialPluginInstallResult> InstallAsync(
        OfficialPluginModule module,
        CancellationToken cancellationToken = default,
        OfficialPluginDownloadOptions? downloadOptions = null,
        Func<PluginInstallConfirmation, Task<bool>>? processConfirmation = null)
        => InstallAsync(module, extraCapabilityPrompter: null, approvedCapabilities: null, cancellationToken, forceEnable: null,
            downloadOptions: downloadOptions, processConfirmation: processConfirmation);

    public static async Task<OfficialPluginInstallResult> InstallAsync(
        OfficialPluginModule module,
        Func<string, List<string>, Task<bool>>? extraCapabilityPrompter,
        IReadOnlyCollection<string>? approvedCapabilities,
        CancellationToken cancellationToken = default,
        bool? forceEnable = null,
        OfficialPluginDownloadOptions? downloadOptions = null,
        Func<PluginInstallConfirmation, Task<bool>>? processConfirmation = null)
    {
        if (module == null) return new OfficialPluginInstallResult { Error = "官方插件条目为空。" };
        if (PluginPaths.UsesRetiredNamespace(module.Id))
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = I18n.T("RetiredPlugin") };
        OfficialPluginCompatibility compatibility = OfficialPluginVersionSelector.Evaluate(module);
        if (!compatibility.IsCompatible)
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = compatibility.Message };
        cancellationToken.ThrowIfCancellationRequested();

        PluginRegistryEntry? previous = PluginRegistryStore.FindEntry(module.Id);
        if (previous != null && SimpleVersion.TryParse(previous.Version, out SimpleVersion installedVersion) &&
            SimpleVersion.TryParse(module.Version, out SimpleVersion requestedVersion) && requestedVersion.CompareTo(installedVersion) < 0)
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = I18n.T("PluginsOfficialStateInstalledNewer") };
        bool enableNewInstallation = forceEnable ?? true;

        string tempRoot = Path.Combine(Path.GetTempPath(), "StarPie-OfficialPlugin-" + Guid.NewGuid().ToString("N"));
        string packagePath = Path.Combine(tempRoot, module.AssetName);
        string extractRoot = Path.Combine(tempRoot, "package");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await DownloadPackageAsync(module, packagePath, downloadOptions, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(extractRoot);
            ExtractPackageSafely(packagePath, extractRoot);

            VerifyModuleManifest(extractRoot, module);
            PluginScanResult scan = PluginScanner.ScanInstalledPlugin(extractRoot, allowReservedIdPrefix: true);
            if (!scan.Accepted || scan.Manifest == null)
            {
                return new OfficialPluginInstallResult
                {
                    PluginId = module.Id,
                    Error = "下载包中的 plugin.json 未通过 StarPie 插件校验：" + scan.DescribeFailure(),
                };
            }

            if (!string.Equals(scan.Manifest.Id, module.Id, StringComparison.OrdinalIgnoreCase))
            {
                return new OfficialPluginInstallResult
                {
                    PluginId = module.Id,
                    Error = $"包内插件 ID 与 catalog 不一致：{scan.Manifest.Id}。",
                };
            }

            if (!string.Equals(scan.Manifest.Version, module.Version, StringComparison.OrdinalIgnoreCase))
            {
                return new OfficialPluginInstallResult
                {
                    PluginId = module.Id,
                    Error = $"包内插件版本与 catalog 不一致：{scan.Manifest.Version}。",
                };
            }

            // 按每个插件分别比对下载后 plugin.json 的实际权限与已告知范围
            if (approvedCapabilities != null)
            {
                var manifestCaps = scan.Manifest.Capabilities ?? new List<string>();
                var unapprovedActual = manifestCaps
                    .Where(c => !approvedCapabilities.Contains(c, StringComparer.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (unapprovedActual.Count > 0)
                {
                    bool allowed = false;
                    if (extraCapabilityPrompter != null)
                    {
                        allowed = await extraCapabilityPrompter(module.Name, unapprovedActual).ConfigureAwait(false);
                    }

                    if (!allowed)
                    {
                        return new OfficialPluginInstallResult
                        {
                            Success = false,
                            PluginId = module.Id,
                            Error = "用户拒绝了实际包声明的额外权限：" + string.Join(", ", unapprovedActual),
                        };
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            previous = PluginRegistryStore.FindEntry(module.Id);
            if (!await ConfirmRuntimeInstallAsync(new PluginInstallConfirmation
            {
                Scan = scan,
                State = previous == null ? PluginCandidateState.Installable : PluginCandidateState.Update,
                Note = previous == null ? "" : I18n.TF("PluginsOfflineReplace", previous.Version, scan.Manifest.Version),
                EnableAfterInstall = previous?.Enabled ?? enableNewInstallation,
            }, processConfirmation).ConfigureAwait(false))
                return new OfficialPluginInstallResult
                {
                    PluginId = module.Id, Cancelled = processConfirmation != null,
                    Error = I18n.T("PluginsProcessConfirmationRequired"),
                };
            cancellationToken.ThrowIfCancellationRequested();

            // A user may change the installed plugin's preference during download or confirmation.
            previous = PluginRegistryStore.FindEntry(module.Id);
            PluginInstallResult result = await PluginHost.CommitInstallAsync(scan, new PluginInstallOptions
            {
                Acknowledged = true,
                AcknowledgedCapabilities = new List<string>(scan.Manifest.Capabilities),
                EnableAfterInstall = previous?.Enabled ?? enableNewInstallation,
                PreloadOnFirstInstall = true,
                OverwriteExisting = true,
                Official = true,
                SourceKind = "OfficialCatalog",
            }, cancellationToken).ConfigureAwait(false);

            return OfficialPluginInstallResult.FromInstallResult(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            AppLogger.LogWarn($"[plugin] 官方插件 {module.Id} 网络下载超时：{ex.Message}");
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = ex.Message, IsNetworkError = true };
        }
        catch (HttpRequestException ex)
        {
            AppLogger.LogWarn($"[plugin] 官方插件 {module.Id} 网络下载失败：{ex.Message}");
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = ex.Message, IsNetworkError = true };
        }
        catch (TimeoutException ex)
        {
            AppLogger.LogWarn($"[plugin] 官方插件 {module.Id} 网络下载超时：{ex.Message}");
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = ex.Message, IsNetworkError = true };
        }
        catch (Exception ex)
        {
            bool isNet = ex is SocketException;
            AppLogger.LogWarn($"[plugin] 官方插件 {module.Id} 下载/安装失败：{ex.Message}");
            return new OfficialPluginInstallResult { PluginId = module.Id, Error = ex.Message, IsNetworkError = isNet };
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
            catch (Exception ex)
            {
                AppLogger.LogWarn($"[plugin] 清理官方插件临时目录失败：{ex.Message}");
            }
        }
    }

    private static async Task DownloadPackageAsync(
        OfficialPluginModule module,
        string destination,
        OfficialPluginDownloadOptions? downloadOptions,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(module.PackageUrl, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith("/Star-Pie/StarPie-Official-Plugins/releases/download/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("catalog 中的 packageUrl 不是 HTTPS 地址。");
        }

        if (module.Size <= 0 || module.Size > MaxPackageSize)
            throw new InvalidDataException($"插件包大小不合法：{module.Size} 字节。");

        TimeSpan timeout = DownloadTimeoutOverrideForTesting ?? TimeSpan.FromSeconds(60);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeout);
        CancellationToken effectiveToken = linkedCts.Token;

        if (downloadOptions?.Channel != OfficialPluginDownloadOptions.ChannelAuto)
        {
            await DownloadFromSourceAsync(module, destination, downloadOptions, effectiveToken, cancellationToken).ConfigureAwait(false);
            return;
        }

        string? preferred = module.PreferredCatalogSource;
        Exception? lastNetworkError = null;
        if (preferred != null && await TrySourceAsync(preferred, module).ConfigureAwait(false)) return;

        // Cached catalogs have no transport provenance. A different source must advertise
        // the identical immutable package before it may supply any bytes.
        var remaining = OfficialPluginDownloadOptions.FixedChannels.Where(channel => channel != preferred).ToArray();
        SourceResponse<OfficialPluginCatalog>[] probes;
        try { probes = await CompareCatalogsAsync(effectiveToken, remaining).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(I18n.T("OfficialPluginTimeoutPackage"), ex);
        }
        foreach (var probe in probes.Where(r => r.Value != null).OrderBy(r => r.Measurement.Milliseconds))
        {
            var match = probe.Value!.Modules.SelectMany(entry => entry.Versions)
                .FirstOrDefault(candidate => IsSamePackage(candidate, module));
            if (match != null && await TrySourceAsync(probe.Measurement.Source, match).ConfigureAwait(false)) return;
        }
        throw lastNetworkError ?? new HttpRequestException(I18n.T("SourceProbeUnavailable"));

        async Task<bool> TrySourceAsync(string channel, OfficialPluginModule candidate)
        {
            string attempt = destination + ".part-" + Guid.NewGuid().ToString("N");
            try
            {
                await DownloadFromSourceAsync(candidate, attempt, new(channel), effectiveToken, cancellationToken, automatic: true).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(attempt, destination);
                return true;
            }
            catch (Exception ex) when (!effectiveToken.IsCancellationRequested && ex is HttpRequestException or TimeoutException)
            {
                // A network failure or unpublished asset is recoverable. Digest, size, path
                // and disk errors remain terminal and cannot be bypassed by trying another source.
                lastNetworkError = ex;
                return false;
            }
            finally { if (File.Exists(attempt)) File.Delete(attempt); }
        }
    }

    private static bool IsSamePackage(OfficialPluginModule m, OfficialPluginModule module) =>
        m.Id == module.Id &&
            m.Version == module.Version && m.PackageUrl == module.PackageUrl && m.Size == module.Size &&
            string.Equals(m.Sha256, module.Sha256, StringComparison.OrdinalIgnoreCase);

    private static async Task DownloadFromSourceAsync(OfficialPluginModule module, string destination,
        OfficialPluginDownloadOptions? downloadOptions, CancellationToken effectiveToken, CancellationToken cancellationToken, bool automatic = false)
    {
        try
        {
            bool atomGit = downloadOptions?.Channel == OfficialPluginDownloadOptions.ChannelAtomGit;
            string transportUrl = atomGit ? await ResolveAtomGitPackageAsync(module, effectiveToken).ConfigureAwait(false)
                : downloadOptions?.GetProxiedUrl(module.PackageUrl) ?? module.PackageUrl;
            if (!Uri.TryCreate(transportUrl, UriKind.Absolute, out Uri? transportUri)) throw new InvalidDataException("Invalid official plugin transport URL.");
            // Only the time to obtain headers is capped per automatic route. The body
            // keeps the operation's full transfer budget even for a slow, healthy stream.
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
            if (automatic) connection.CancelAfter(ResponseHeaderTimeoutOverrideForTesting ?? TimeSpan.FromSeconds(10));
            using HttpResponseMessage response = atomGit ? await SendAtomGitAsync(transportUrl, connection.Token).ConfigureAwait(false)
                : await GetHttpClient().GetAsync(transportUri, HttpCompletionOption.ResponseHeadersRead, connection.Token).ConfigureAwait(false);
            connection.CancelAfter(Timeout.InfiniteTimeSpan);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length > MaxPackageSize)
                throw new InvalidDataException("插件包超过 100 MiB 安全上限。");

            Stream input;
            try
            {
                input = await response.Content.ReadAsStreamAsync(effectiveToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                throw new HttpRequestException(ex.Message, ex);
            }

            await using (input)
            {
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    int read;
                    try
                    {
                        read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), effectiveToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or SocketException)
                    {
                        throw new HttpRequestException(ex.Message, ex);
                    }

                    if (read <= 0) break;

                    total += read;
                    if (total > MaxPackageSize) throw new InvalidDataException("插件包超过 100 MiB 安全上限。");
                    hasher.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), effectiveToken).ConfigureAwait(false);
                }
                await output.FlushAsync(effectiveToken).ConfigureAwait(false);

                if (total != module.Size)
                    throw new InvalidDataException($"插件包大小校验失败：catalog={module.Size}，实际={total}。");

                string actual = Convert.ToHexString(hasher.GetHashAndReset());
                if (!string.Equals(actual, module.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("插件包 SHA-256 校验失败，文件可能已被替换或损坏。");
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(I18n.T("OfficialPluginTimeoutPackage"), ex);
        }
    }

    internal static async Task<bool> ConfirmRuntimeInstallAsync(PluginInstallConfirmation info,
        Func<PluginInstallConfirmation, Task<bool>>? confirmation)
    {
        if (!info.Scan.Accepted || info.Scan.Manifest == null) return false;
        if (info.Scan.Runtime != PluginRuntimeTypes.Process) return true;
        return confirmation != null && await confirmation(info).ConfigureAwait(false);
    }

    private static void VerifyModuleManifest(string packageRoot, OfficialPluginModule catalogModule)
    {
        string path = Path.Combine(packageRoot, "module.manifest.json");
        if (!File.Exists(path)) throw new InvalidDataException("插件包缺少 module.manifest.json。");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException(I18n.T("PluginsPackageRuntimeInvalid"));
        string packageId = root.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() ?? "" : "";
        string packageVersion = root.TryGetProperty("version", out JsonElement versionElement) ? versionElement.GetString() ?? "" : "";
        if (!string.Equals(packageId, catalogModule.Id, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(packageVersion, catalogModule.Version, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("module.manifest.json 的模块 ID 或版本与官方 catalog 不一致。");

        if (root.TryGetProperty("runtime", out JsonElement runtimeElement) &&
            runtimeElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new InvalidDataException(I18n.T("PluginsPackageRuntimeInvalid"));
        string? declaredRuntime = runtimeElement.ValueKind == JsonValueKind.String ? runtimeElement.GetString() : null;
        if (!PluginRuntimeTypes.TryNormalize(declaredRuntime, out string runtime) ||
            !PluginRuntimeTypes.TryNormalize(catalogModule.Runtime, out string expectedRuntime) || runtime != expectedRuntime)
            throw new InvalidDataException(I18n.T("PluginsPackageRuntimeInvalid"));
        if (runtime == PluginRuntimeTypes.Process)
        {
            PluginPackageIntegrity.VerifyFiles(packageRoot, root);
            VerifyPluginRuntime(packageRoot, runtime);
            return;
        }

        string assembly = root.TryGetProperty("assembly", out JsonElement assemblyElement) ? assemblyElement.GetString() ?? "" : "";
        string expectedHash = root.TryGetProperty("assemblySha256", out JsonElement hashElement) ? hashElement.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(assembly) || string.IsNullOrWhiteSpace(expectedHash))
            throw new InvalidDataException("module.manifest.json 缺少程序集完整性字段。");
        if (!string.Equals(Path.GetFileName(assembly), assembly, StringComparison.Ordinal))
            throw new InvalidDataException("module.manifest.json 的程序集路径必须是包根目录下的文件名。");

        string assemblyPath = Path.Combine(packageRoot, assembly);
        if (!File.Exists(assemblyPath)) throw new InvalidDataException("插件包中的主程序集不存在。");
        using FileStream stream = File.OpenRead(assemblyPath);
        string actualHash = Convert.ToHexString(SHA256.HashData(stream));
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("插件主程序集 SHA-256 校验失败。");
        VerifyPluginRuntime(packageRoot, runtime);
    }

    private static void VerifyPluginRuntime(string packageRoot, string expectedRuntime)
    {
        // 使用与真正扫描相同的读取规则，包含属性大小写、默认 runtime 及 null 防御。
        if (!PluginManifestReader.TryLoad(Path.Combine(packageRoot, "plugin.json"), out PluginManifest plugin,
                out _, out _, allowReservedIdPrefix: true) || plugin.Runtime != expectedRuntime)
            throw new InvalidDataException(I18n.T("PluginsPackageRuntimeInvalid"));
    }
    private static void ExtractPackageSafely(string packagePath, string destination)
    {
        string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using ZipArchive archive = ZipFile.OpenRead(packagePath);
        long expandedSize = 0;
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (archive.Entries.Count > 512)
            throw new InvalidDataException(I18n.T("PluginsOfflineArchiveInvalid"));
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(Path.Combine(destination, relative));
            expandedSize = checked(expandedSize + entry.Length);
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || relative.Contains(':') ||
                !targets.Add(target) || expandedSize > MaxPackageSize)
                throw new InvalidDataException(I18n.T("PluginsOfflineArchiveInvalid"));

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            string? parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    internal static void ValidateCatalog(OfficialPluginCatalog? catalog)
    {
        if (catalog == null) throw new InvalidDataException("官方插件 catalog 为空。");
        if (catalog.SchemaVersion != 2) throw new InvalidDataException("不支持的官方插件 catalog 版本；需要 catalog v2。请手动刷新目录。");
        if (catalog.Modules == null) throw new InvalidDataException("官方插件 catalog 缺少 modules。");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (OfficialPluginCatalogEntry entry in catalog.Modules)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id) || !entry.Id.StartsWith("starpie.", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("catalog 含有非法官方插件 ID。");
            if (!ids.Add(entry.Id)) throw new InvalidDataException($"catalog 含有重复插件：{entry.Id}。");
            if (entry.Versions == null || entry.Versions.Count == 0)
                throw new InvalidDataException($"插件 {entry.Id} 缺少历史版本。");
            var versions = new HashSet<string>(StringComparer.Ordinal);
            foreach (OfficialPluginModule module in entry.Versions)
            {
                if (module == null) throw new InvalidDataException($"插件 {entry.Id} 含有空版本。");
                module.Id = entry.Id;
                if (!SimpleVersion.TryParse(module.Version, out SimpleVersion version) || !versions.Add(version.ToString()))
                    throw new InvalidDataException($"插件 {entry.Id} 的版本无效或重复：{module.Version}。");
                if (string.IsNullOrWhiteSpace(module.Name) || !OfficialPluginVersionSelector.HasValidRequirements(module))
                    throw new InvalidDataException($"插件 {entry.Id} v{module.Version} 缺少合法名称或兼容要求。");
                if (!Uri.TryCreate(module.PackageUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                    !uri.AbsolutePath.StartsWith("/Star-Pie/StarPie-Official-Plugins/releases/download/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"插件 {entry.Id} 的下载地址不是官方 GitHub Release 地址。");
                if (string.IsNullOrWhiteSpace(module.ReleaseTag) || string.IsNullOrWhiteSpace(module.AssetName) || !module.AssetName.EndsWith(".spkg", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(uri.AbsolutePath), module.AssetName, StringComparison.Ordinal) ||
                    !uri.AbsolutePath.StartsWith("/Star-Pie/StarPie-Official-Plugins/releases/download/" + Uri.EscapeDataString(module.ReleaseTag) + "/", StringComparison.Ordinal))
                    throw new InvalidDataException($"插件 {entry.Id} 的资产名或发布标签与地址不一致。");
                if (module.Size <= 0 || module.Size > MaxPackageSize || string.IsNullOrEmpty(module.Sha256) || module.Sha256.Length != 64 || !module.Sha256.All(Uri.IsHexDigit))
                    throw new InvalidDataException($"插件 {entry.Id} 的包大小或 SHA-256 不合法。");
                var featureIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (OfficialPluginFeature feature in module.Features ?? new List<OfficialPluginFeature>())
                    if (feature == null || string.IsNullOrWhiteSpace(feature.Id) || string.IsNullOrWhiteSpace(feature.Name) || !featureIds.Add(feature.Id))
                        throw new InvalidDataException($"插件 {entry.Id} 含有无效或重复的功能条目。");
            }
        }
        // 网络、缓存、离线种子都先走完整校验，再从当前宿主可见的目录中排除旧包。
        catalog.Modules.RemoveAll(entry => PluginPaths.UsesRetiredNamespace(entry.Id));
    }
}
