using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.App;

/// <summary>
/// Local C# presentation preferences. Kept separate from the Python settings.json,
/// and never stored in SQL Server or used to change document data.
/// </summary>
internal sealed class EstimateUiSettings
{
    public bool TotalsHidden { get; set; } = false;
    // Legacy JSON flags retained for backward compatibility; tutorial hint banners are no longer rendered.
    public bool EstimateHintHidden { get; set; } = false;
    public bool MaterialsHintHidden { get; set; } = false;
    public bool KsHintHidden { get; set; } = false;
    public bool KsListOpen { get; set; } = true;
    public double KsTreeWidth { get; set; } = 300;
    public bool KsTilesHidden { get; set; } = false;
    // null = automatic; older true/false JSON values retain the explicit choice.
    public bool? PurchaseVisible { get; set; }
    private bool _purchaseChoiceChanged;
    private JsonObject? _localBaseline;
    private static readonly object SaveGate = new();

    internal void ChoosePurchaseVisibility(bool visible)
    {
        PurchaseVisible = visible;
        _purchaseChoiceChanged = true;
    }

    internal void ResetPurchaseVisibility()
    {
        PurchaseVisible = null;
        _purchaseChoiceChanged = true;
    }

    internal void RefreshPurchasePreference()
    {
        if (!_purchaseChoiceChanged && HasSettingsFile())
            PurchaseVisible = LoadFromPath(FilePath).PurchaseVisible;
    }
    public bool AreaUnitVisible { get; set; } = false;
    public bool AreaTotalVisible { get; set; } = false;
    public bool BasisVisible { get; set; } = false;
    public double TableZoom { get; set; } = 1.0;
    // Python main_window.set_font_scale: масштаб всего интерфейса (theme.FONT_SCALES).
    public double FontScale { get; set; } = 1.0;
    public bool WrapNames { get; set; } = true;
    public List<int> StageModeKp { get; set; } = new();
    public bool InlineStagesPanelHidden { get; set; }
    public Dictionary<string, double> ColumnWidths { get; set; } = new();
    public List<string> ColumnOrder { get; set; } = new();
    public Dictionary<int, List<string>> StageColumnOrders { get; set; } = new();
    public List<string> HiddenColumns { get; set; } = new();

    // Assigned only by the friend checks assembly before opening hidden editors.
    // Normal application processes keep their existing profile path.
    internal static string? CheckProfileDirectory { get; set; }
    private static string FilePath => CheckProfileDirectory is { } isolated
        ? Path.Combine(isolated, "estimate-ui.json") : Path.Combine(
        GmcSmeta.Core.Isolation.IsolatedProfile.ApplicationData,
        "GMC-Smeta-Next", "estimate-ui.json");

    /// <summary>Путь к настройкам — для «О программе» (config.settings_path() в Python).</summary>
    internal static string SettingsFilePath => FilePath;

    public static EstimateUiSettings Load() => LoadFromPath(FilePath);

    private static bool HasSettingsFile()
    {
        try { return File.Exists(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(FilePath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
            (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
        { return false; }
    }

    /// <summary>Read preferences without allowing a damaged JSON file to break WPF startup.</summary>
    internal static EstimateUiSettings LoadFromPath(string path)
    {
        try
        {
            path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path);
            var settings = File.Exists(path)
                ? Normalize(JsonSerializer.Deserialize<EstimateUiSettings>(File.ReadAllText(path))
                    ?? new EstimateUiSettings())
                : new EstimateUiSettings();
            settings._localBaseline = Snapshot(settings);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Do not silently overwrite the user's damaged preferences on the next Save().
            try { File.Move(path, GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path + ".corrupt-" + Guid.NewGuid().ToString("N"))); }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && moveError is InvalidOperationException))
            {
                // Best-effort recovery; starting the app is more important than the backup.
            }
            return new EstimateUiSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
        {
            return new EstimateUiSettings();
        }
    }

    /// <summary>Sanitize optional lists and UI zoom without changing document data.</summary>
    private static EstimateUiSettings Normalize(EstimateUiSettings settings)
    {
        if (!double.IsFinite(settings.FontScale) || settings.FontScale is < 0.9 or > 1.3)
            settings.FontScale = 1.0;
        settings.TableZoom = double.IsFinite(settings.TableZoom)
            ? Math.Clamp(settings.TableZoom, 0.8, 1.8) : 1.0;
        settings.KsTreeWidth = double.IsFinite(settings.KsTreeWidth)
            ? Math.Clamp(settings.KsTreeWidth, 180, 600) : 300;
        settings.StageModeKp ??= new List<int>();
        settings.ColumnWidths = (settings.ColumnWidths ?? new Dictionary<string, double>())
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) &&
                double.IsFinite(pair.Value) && pair.Value is >= 35 and <= 1600)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        settings.ColumnOrder = (settings.ColumnOrder ?? new List<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        settings.StageColumnOrders = (settings.StageColumnOrders ?? new Dictionary<int, List<string>>())
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).ToList());
        settings.HiddenColumns = (settings.HiddenColumns ?? new List<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        return settings;
    }

    private static JsonObject Snapshot(EstimateUiSettings settings) =>
        JsonSerializer.SerializeToNode(settings)!.AsObject();

    // Cached pages have separate settings instances. On reattach apply the
    // latest layout, without treating it as a new user modification.
    internal void RefreshColumnPreferences()
    {
        if (!HasSettingsFile()) return;
        var latest = LoadFromPath(FilePath);
        ColumnWidths = latest.ColumnWidths;
        ColumnOrder = latest.ColumnOrder;
        StageColumnOrders = latest.StageColumnOrders;
        InlineStagesPanelHidden = latest.InlineStagesPanelHidden;
        HiddenColumns = latest.HiddenColumns;
        AreaUnitVisible = latest.AreaUnitVisible;
        AreaTotalVisible = latest.AreaTotalVisible;
        BasisVisible = latest.BasisVisible;
        TableZoom = latest.TableZoom;
        RefreshPurchasePreference();
        if (_localBaseline is not null)
        {
            var refreshed = Snapshot(this);
            foreach (var name in new[] { nameof(ColumnWidths), nameof(ColumnOrder), nameof(StageColumnOrders), nameof(InlineStagesPanelHidden), nameof(HiddenColumns),
                nameof(AreaUnitVisible), nameof(AreaTotalVisible), nameof(BasisVisible), nameof(TableZoom) })
                _localBaseline[name] = refreshed[name]?.DeepClone();
        }
    }

    public void Save() => SaveToPath(FilePath);

    internal void SaveToPath(string path)
    {
        lock (SaveGate)
        {
            string? temporary = null;
            try
            {
                Normalize(this);
                path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path);
                var directory = Path.GetDirectoryName(path)!;
                GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(directory);
                var latest = File.Exists(path) ? LoadFromPath(path) : new EstimateUiSettings();
                // Only fields explicitly changed by this instance since its
                // last local snapshot may replace values from another page.
                if (!_purchaseChoiceChanged) PurchaseVisible = latest.PurchaseVisible;
                var local = Snapshot(this);
                var merged = Snapshot(latest);
                foreach (var (name, value) in local)
                {
                    if (name == nameof(StageColumnOrders))
                    {
                        // Cached KP views may save different layouts. Merge only
                        // changed document entries, not the whole stale map.
                        var orders = merged[name] as JsonObject ?? new JsonObject();
                        if (value is JsonObject localOrders)
                            foreach (var (key, order) in localOrders)
                                if (!JsonNode.DeepEquals((_localBaseline?[name] as JsonObject)?[key], order))
                                    orders[key] = order?.DeepClone();
                        if (merged[name] is null) merged[name] = orders;
                        continue;
                    }
                    if (name == nameof(PurchaseVisible) && _purchaseChoiceChanged ||
                        _localBaseline is null || !JsonNode.DeepEquals(_localBaseline[name], value))
                        merged[name] = value?.DeepClone();
                }
                temporary = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path + "." + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(temporary, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temporary), GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path), overwrite: true);
                // Keep the local baseline, not the merged snapshot: a hidden
                // cached page still has its old controls until reattached.
                _localBaseline = local;
                _purchaseChoiceChanged = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
            {
                // Personal UI settings are best-effort; never fail editing or SQL saves.
            }
            finally
            {
                if (temporary is not null)
                    try { File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temporary)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException)) { }
            }
        }
    }
}
