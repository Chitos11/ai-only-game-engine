namespace Engine.Cli;

public sealed partial class UiElement
{
    internal string? DeclaredKey;
    internal Languages? Translations;
    public string? TextKey { get; internal set; }
    private MessageCache? cache;
    private string? text;

    // Parent visibility is resolved after the binder runs. A hidden row can omit its values.
    private string? missingArgument;

    public string Text
    {
        get
        {
            if (Input?.Display is { Length: > 0 } value) return value;
            if (text != null || TextKey == null) return text ?? "";
            var message = Message(TextKey);
            if ((missingArgument ?? message.MissingArgument([])) is { } missing)
            {
                if (!Visible) return "";
                throw new InvalidDataException($"UI element '{Name}' translation '{TextKey}' requires value '{missing}'.");
            }
            return text = message.Read([]);
        }
    }

    private TextMessage Message(string key) => (Translations ??
        throw new InvalidDataException($"Enable UiProfile.Languages to use '{key}'.")).Find(key);

    internal void SetMessage(string key, ReadOnlySpan<TextValue> values)
    {
        var message = Message(key);
        missingArgument = message.MissingArgument(values);
        text = missingArgument == null ? message.Read(values, cache ??= new()) : null;
        TextKey = key;
    }
}

public sealed partial class UiLayout
{
    internal Languages? Translations { get; private set; }
    internal bool AllLanguages { get; private set; }
    /// <summary>Language selected by --language or the profile, before any in-game changes.</summary>
    public string? InitialLanguage { get; private set; }
    public string? Language => Translations?.Current;

    internal IEnumerable<UiElement> Definitions => names.Values.Concat(Lists.SelectMany(l => l.Template.Values));

    internal Languages ReadLanguages(LanguageFiles files, string layoutFile) =>
        new(files, layoutFile, Definitions.Select(e => e.DeclaredKey).OfType<string>());

    internal void Configure(LanguageFiles? files, string layoutFile, string? language)
    {
        if (files == null)
        {
            if (Definitions.FirstOrDefault(e => e.DeclaredKey != null) is { } item)
                throw new InvalidDataException($"Enable UiProfile.Languages to use '{item.DeclaredKey}'.");
            return;
        }
        Translations = ReadLanguages(files, layoutFile);
        Translations.Validate();
        AllLanguages = language == "all";
        if (language != null && !AllLanguages) Translations.Select(language);
        InitialLanguage = Language;
        foreach (var item in Definitions) item.Translations = Translations;
    }

    private Languages Catalog => Translations ?? throw new InvalidDataException("Enable UiProfile.Languages first.");

    /// <summary>The next binding uses this language. Keep focus and scrolling, cancel old activations.</summary>
    public void ChangeLanguage(string code)
    {
        if (code == Language) return;
        Catalog.Select(code);
        Cancel();
    }

    public string Translate(string key, params ReadOnlySpan<TextValue> values) =>
        Catalog.Find(key).Read(values);

    /// <summary>Bind translated text and retain the key for diagnostics. Keeps the current visibility and state.</summary>
    public void SetMessage(string name, string key, params ReadOnlySpan<TextValue> values) =>
        FieldForBinding(name).SetMessage(key, values);
}
