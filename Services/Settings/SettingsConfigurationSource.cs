namespace BooksMetadataBaker.Services.Settings;

/// <summary>
/// Layers the settings saved on the settings page into IConfiguration. Added
/// last, so saved values win over environment variables and appsettings.json.
/// Reloads whenever the store changes, so services that read IConfiguration
/// per request pick up new values without a restart.
/// </summary>
public sealed class SettingsConfigurationSource(SettingsStore store) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new SettingsConfigurationProvider(store);
}

public sealed class SettingsConfigurationProvider : ConfigurationProvider
{
    private readonly SettingsStore store;

    public SettingsConfigurationProvider(SettingsStore store)
    {
        this.store = store;
        store.Changed += () =>
        {
            Load();
            OnReload();
        };
    }

    public override void Load()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in store.GetAll())
            data[key] = value;
        Data = data;
    }
}
