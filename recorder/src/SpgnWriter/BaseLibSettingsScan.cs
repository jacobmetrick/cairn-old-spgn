using System.Reflection;

namespace SpgnWriter;

/// <summary>
/// The settings a mod registers with BaseLib's config registry (<c>BaseLib.Config.ModConfigRegistry</c>), by reflection:
/// the properties its config saves to <c>mod_configs</c> (spgn-spec E13 part C, scanned config). This is the standing
/// exception to the rule against naming mods (CLAUDE.md, docs/BASELIB-SETTINGS-SCAN.md): a shared library's registry,
/// read generically, with no reference to BaseLib. With BaseLib absent, or a version of another shape, it lists nothing.
/// </summary>
public sealed class BaseLibSettingsScan : ISettingsScan
{
    public const string RegistryType = "BaseLib.Config.ModConfigRegistry";

    private readonly Func<string, Type?> _typeByName;
    private readonly Action<string>? _log;
    private readonly object _lock = new();
    private readonly Dictionary<string, IReadOnlyList<string>> _cache = new(StringComparer.Ordinal);
    private bool _resolved;
    private MethodInfo? _get;

    /// <param name="typeByName">Finds a loaded type by its full name (the recorder's is Harmony's <c>AccessTools.TypeByName</c>).</param>
    /// <param name="log">Where the reasons a scan did not happen go.</param>
    public BaseLibSettingsScan(Func<string, Type?> typeByName, Action<string>? log = null)
    {
        _typeByName = typeByName;
        _log = log;
    }

    public IReadOnlyList<string>? Settings(string mod)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(mod, out var cached)) return cached;
            IReadOnlyList<string>? result = null;
            try
            {
                if (Get() is { } get && get.Invoke(null, new object?[] { mod }) is { } config) result = Properties(config);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log?.Invoke($"Mod settings not scanned for {mod}: {ex.GetBaseException().Message}");
            }
            // A mod registers its config once, at its init; one that has none yet may register later.
            if (result != null) _cache[mod] = result;
            return result;
        }
    }

    private MethodInfo? Get()
    {
        if (_resolved) return _get;
        _resolved = true;
        var registry = _typeByName(RegistryType);
        _get = registry?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) });
        if (registry != null && _get == null) _log?.Invoke($"{RegistryType} has no Get(string); mod settings are not scanned.");
        return _get;
    }

    /// <summary>
    /// The names of the public static settable properties a config saves: BaseLib's own list (its
    /// <c>ConfigProperties</c> field) when it has one, else the same rule (no <c>ConfigIgnore</c>), in declaration
    /// order. Null when there are none.
    /// </summary>
    public static IReadOnlyList<string>? Properties(object config)
    {
        const BindingFlags Static = BindingFlags.Public | BindingFlags.Static;
        IEnumerable<PropertyInfo> properties = OwnList(config) ?? config.GetType().GetProperties(Static)
            .Where(p => !p.GetCustomAttributes(true).Any(a => a.GetType().Name == "ConfigIgnoreAttribute"))
            .OrderBy(p => p.MetadataToken);
        var names = properties
            .Where(p => p.GetMethod is { IsStatic: true, IsPublic: true } && p.SetMethod is { IsPublic: true })
            .Select(p => p.Name).Distinct(StringComparer.Ordinal).ToList();
        return names.Count == 0 ? null : names;
    }

    private static IEnumerable<PropertyInfo>? OwnList(object config)
    {
        for (var type = config.GetType(); type != null; type = type.BaseType)
            if (type.GetField("ConfigProperties", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    ?.GetValue(config) is IEnumerable<PropertyInfo> own)
                return own.ToList();
        return null;
    }
}
