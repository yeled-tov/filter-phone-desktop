namespace FilterPhone.Core.Store;

/// <summary>
/// The programs FilterPhone's own store offers, in place of the Microsoft Store that it blocks. The list is part of the
/// program and not of the server: where a program is downloaded from, who must have signed it and how it is started are
/// fixed here, so nothing outside can make the service install anything else. The server only says whether the store is
/// on for this PC and which sites are blocked on it anyway.
/// </summary>
public static class StoreCatalog
{
    public static IReadOnlyList<StoreApp> All { get; } =
    [
        new("office", "work", "Microsoft Office", "Word, Excel, PowerPoint ו-Outlook")
        {
            Note = "לשימוש קבוע צריך מנוי Microsoft 365 (אישי או משפחתי). ההורדה גדולה — עד חצי שעה.",
            Program = new ProgramSource(["Microsoft Corporation"], ["/configure", ProgramSource.Folder + "office.xml"])
            {
                Direct = new Uri("https://officecdn.microsoft.com/pr/wsus/setup.exe"),
                Files = new Dictionary<string, string> { ["office.xml"] = OfficeSetup },
                InstalledAs = ["Microsoft 365", "Microsoft Office", "Office 16"],
                Shortcuts = ["Word"],
                Timeout = TimeSpan.FromHours(2),
            },
        },
        new("libreoffice", "work", "LibreOffice", "מסמכים, גיליונות ומצגות — חינם")
        {
            Note = "פותח ושומר גם קבצים של Word, Excel ו-PowerPoint. בלי מנוי.",
            Program = new ProgramSource(["The Document Foundation"], ["/qn", "/norestart", "UI_LANGS=he,en_US", "ISCHECKFORPRODUCTUPDATES=0"])
            {
                Index = new Uri("https://download.documentfoundation.org/libreoffice/stable/"),
                Latest = StoreReleases.LibreOffice,
                Msi = true,
                InstalledAs = ["LibreOffice"],
                Shortcuts = ["LibreOffice"],
            },
        },
        new("office_web", "work", "Office באינטרנט", "Word ו-Excel בחלון משלהם, חינם") { Address = new Uri("https://m365.cloud.microsoft/") },
        new("gdocs", "work", "Google Docs", "מסמכים של Google") { Address = new Uri("https://docs.google.com/document/") },
        new("gsheets", "work", "Google Sheets", "גיליונות של Google") { Address = new Uri("https://docs.google.com/spreadsheets/") },
        new("reader", "work", "Adobe Acrobat Reader", "מילוי, חתימה והדפסה של קובצי PDF")
        {
            Note = "קובצי PDF נפתחים גם בכרום, בלי להתקין כלום. ההורדה גדולה (כ-770 מגה).",
            Program = new ProgramSource(["Adobe Inc."], ["/sAll", "/rs", "/msi", "EULA_ACCEPT=YES"])
            {
                Index = new Uri("https://rdc.adobe.io/reader/products?lang=mui&site=enterprise&os=Windows%2011&country=US&nativeOs=Windows%2010&api_key=dc-get-adobereader-cdn"),
                Latest = StoreReleases.AcrobatReader,
                InstalledAs = ["Adobe Acrobat"],
                Shortcuts = ["Adobe Acrobat", "Acrobat Reader"],
            },
        },

        new("chatgpt", "ai", "ChatGPT", "העוזר החכם של OpenAI") { Address = new Uri("https://chatgpt.com/") },
        new("gemini", "ai", "Gemini", "העוזר החכם של Google") { Address = new Uri("https://gemini.google.com/app") },
        new("claude", "ai", "Claude", "העוזר החכם של Anthropic") { Address = new Uri("https://claude.ai/") },

        new("whatsapp", "talk", "WhatsApp", "ההודעות מהטלפון, בחלון משלהן") { Address = new Uri("https://web.whatsapp.com/") },
        new("gmail", "talk", "Gmail", "הדואר של Google") { Address = new Uri("https://mail.google.com/mail/") },
        new("zoom", "talk", "Zoom", "שיעורים ופגישות בווידאו")
        {
            Program = new ProgramSource(["Zoom Communications, Inc.", "Zoom Video Communications, Inc."], ["/qn", "/norestart", "ZoomAutoUpdate=true"])
            {
                Direct = new Uri("https://zoom.us/client/latest/ZoomInstallerFull.msi?archType=x64"),
                Msi = true,
                InstalledAs = ["Zoom"],
                Shortcuts = ["Zoom Workplace", "Zoom"],
            },
        },

        new("sefaria", "tools", "ספריא", "ספריית הטקסטים התורניים") { Address = new Uri("https://www.sefaria.org.il/") },
        new("gtranslate", "tools", "Google Translate", "תרגום") { Address = new Uri("https://translate.google.com/") },
        new("gcalendar", "tools", "Google Calendar", "יומן ותזכורות") { Address = new Uri("https://calendar.google.com/") },
        new("drive", "tools", "Google Drive", "הקבצים מהענן, בתוך סייר הקבצים")
        {
            Program = new ProgramSource(["Google LLC"], ["--silent", "--desktop_shortcut"])
            {
                Direct = new Uri("https://dl.google.com/drive-file-stream/GoogleDriveSetup.exe"),
                InstalledAs = ["Google Drive"],
                Shortcuts = ["Google Drive"],
            },
        },
    ];

    public static StoreApp? Find(string id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>Microsoft's own deployment file: the apps of a home subscription, in Hebrew, without questions, updating by themselves.</summary>
    private const string OfficeSetup = """
        <Configuration>
          <Add OfficeClientEdition="64" Channel="Current">
            <Product ID="O365HomePremRetail">
              <Language ID="he-il" />
              <Language ID="en-us" />
              <ExcludeApp ID="Groove" />
              <ExcludeApp ID="Lync" />
              <ExcludeApp ID="Teams" />
            </Product>
          </Add>
          <Updates Enabled="TRUE" />
          <Display Level="None" AcceptEULA="TRUE" />
        </Configuration>
        """;
}

/// <summary>
/// One entry of the store: a program that is installed from its maker (<see cref="Program"/>), or a site that Chrome
/// installs as a program with a window and an icon of its own (<see cref="Address"/>) — filtered like every site.
/// </summary>
public sealed record StoreApp(string Id, string Group, string Title, string About)
{
    /// <summary>What to know before installing.</summary>
    public string Note { get; init; } = string.Empty;

    public Uri? Address { get; init; }

    public ProgramSource? Program { get; init; }
}

/// <summary>
/// Where a program comes from and how it is installed silently. The installer runs only when Windows confirms that one of
/// <paramref name="Publishers"/> signed it.
/// </summary>
public sealed record ProgramSource(IReadOnlyList<string> Publishers, IReadOnlyList<string> Arguments)
{
    /// <summary>In an argument: the folder the installer and its <see cref="Files"/> are in.</summary>
    public const string Folder = "%folder%\\";

    /// <summary>An address that always gives the newest version (such a program also updates itself).</summary>
    public Uri? Direct { get; init; }

    /// <summary>A page of the maker that names the newest version, and how to read it.</summary>
    public Uri? Index { get; init; }

    public Func<string, StoreRelease?>? Latest { get; init; }

    public bool Msi { get; init; }

    /// <summary>Text files the installer needs next to it.</summary>
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();

    /// <summary>How its name begins in Windows' list of installed programs.</summary>
    public IReadOnlyList<string> InstalledAs { get; init; } = [];

    /// <summary>Its shortcuts in the Start menu, the first that exists opens the program.</summary>
    public IReadOnlyList<string> Shortcuts { get; init; } = [];

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(20);
}

/// <summary>The newest version of a program and where its installer is.</summary>
public sealed record StoreRelease(string Version, Uri Address);
