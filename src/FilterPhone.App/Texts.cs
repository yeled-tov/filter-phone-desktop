using System.Globalization;
using System.Windows.Media;
using FilterPhone.Core.Status;
using FilterPhone.Core.Store;

namespace FilterPhone.App;

/// <summary>All user-facing Hebrew text. Technical codes never reach the user without a sentence.</summary>
public static class Texts
{
    public static string StateTitle(OverallState s) => Core.Support.StateText.Hebrew(s);

    public static string StateExplanation(OverallState s) => s switch
    {
        OverallState.Protected =>
            "סינון האתרים, רכיב סינון התמונות בכרום, הגבלת הדפדפנים וחסימת החנות נבדקו ועברו.",
        OverallState.ProtectedWithLimitations =>
            "הסינון בכרום פעיל ונבדק. במחשב הזה חלק מהחסימות לא נעשות מראש, אלא בסגירה מיידית של מה שנפתח. פרטים בהמשך.",
        OverallState.Connecting => "כרום מתקין את רכיב הסינון. עד שהוא מותקן, אתרים לא נפתחים — כדי שלא תהיה גלישה בלי סינון.",
        OverallState.ServerUnavailable => "שרת הסינון לא זמין כרגע, ולכן ייתכן שאתרים לא ייפתחו. בדקו את החיבור לאינטרנט. ננסה שוב אוטומטית.",
        OverallState.FilteringTestFailed => "אחד מרכיבי הסינון בכרום לא עובד כמו שצריך. פרטים ברשימה למטה. אם זה נמשך — פנו לתמיכה.",
        OverallState.AdminActionRequired => "נדרשת פעולה של מנהל המחשב. פרטים ברשימה למטה.",
        OverallState.DeviceInactive => "המכשיר לא פעיל בשרת (ממתין לאישור, הושבת או הוסר). פנו לתמיכה.",
        OverallState.Paused => "מנהל המערכת השהה את ההגנה מהדשבורד (מצב תחזוקה). כל ההגנה כבויה זמנית, והיא תחזור לבד בתום ההשהיה. אם כרום פתוח, סגרו ופתחו אותו כדי שזה יחול מיד.",
        OverallState.NotEnrolled => "כדי להתחיל, הצטרפו לשירות או הזינו קוד הפעלה שקיבלתם מ-FilterPhone.",
        OverallState.AwaitingApproval => "הבקשה התקבלה ומחכה לאישור. אחרי האישור המחשב מתחבר לבד.",
        OverallState.RegistrationRejected => "הבקשה לא אושרה. אפשר לשלוח בקשה חדשה.",
        _ => string.Empty,
    };

    public static string LayerName(string layer) => layer switch
    {
        Layers.Enrollment => "הפעלת המכשיר",
        Layers.ChromeOnly => "גלישה ב-Google Chrome בלבד",
        Layers.ChromePolicy => "הגדרות Chrome",
        Layers.StoreBlock => "חסימת חנות Microsoft",
        Layers.SecureDns => "סינון אתרים בכרום (DNS מסנן)",
        Layers.ChromeExtension => "רכיב סינון התמונות בכרום",
        _ => layer,
    };

    // ---- the store

    public static string StoreGroup(string group) => group switch
    {
        "work" => "עבודה ולימודים",
        "ai" => "בינה מלאכותית",
        "talk" => "דואר, הודעות ופגישות",
        _ => "כלים",
    };

    /// <summary>The colour of a program's tile and the drawing in it (our own drawings, not the makers' logos).</summary>
    public static (Color Color, string Icon) StoreLook(string id) => id switch
    {
        "office" => (Color.FromRgb(0xC4, 0x43, 0x1F), "IconDocs"),
        "office_web" => (Color.FromRgb(0x18, 0x5A, 0xBD), "IconDocs"),
        "libreoffice" => (Color.FromRgb(0x1C, 0x7C, 0x2E), "IconNote"),
        "gdocs" => (Color.FromRgb(0x2F, 0x6F, 0xDE), "IconNote"),
        "gsheets" => (Color.FromRgb(0x18, 0x80, 0x38), "IconGrid"),
        "reader" => (Color.FromRgb(0xB3, 0x1E, 0x1E), "IconPage"),
        "chatgpt" => (Color.FromRgb(0x14, 0x7D, 0x66), "IconSpark"),
        "gemini" => (Color.FromRgb(0x4B, 0x62, 0xC9), "IconSpark"),
        "claude" => (Color.FromRgb(0xB8, 0x5C, 0x3C), "IconSpark"),
        "whatsapp" => (Color.FromRgb(0x15, 0x85, 0x4B), "IconChat"),
        "gmail" => (Color.FromRgb(0xC5, 0x38, 0x2C), "IconMail"),
        "zoom" => (Color.FromRgb(0x22, 0x66, 0xD9), "IconVideo"),
        "sefaria" => (Color.FromRgb(0x2B, 0x4C, 0x7E), "IconBook"),
        "gtranslate" => (Color.FromRgb(0x3A, 0x6F, 0xC9), "IconGlobe"),
        "gcalendar" => (Color.FromRgb(0x1F, 0x6F, 0xC4), "IconCalendar"),
        "drive" => (Color.FromRgb(0x9A, 0x6B, 0x00), "IconCloud"),
        _ => (Color.FromRgb(0x0B, 0x78, 0xBD), "IconApps"),
    };

    public static string StoreLine(StoreItemStatus s) => s.State switch
    {
        StoreState.Waiting => "ממתין לתורו…",
        StoreState.Downloading => s.Progress > 0 ? $"מוריד… {(int)(s.Progress * 100)}%" : "מוריד…",
        StoreState.Installing => "מתקין… אפשר להמשיך לעבוד בינתיים.",
        _ when s.Problem is { } problem => problem switch
        {
            StoreProblems.Download => "ההורדה לא הסתיימה. בדקו את החיבור לאינטרנט ונסו שוב.",
            StoreProblems.NotTrusted => "הקובץ שהורד לא חתום על ידי היצרן, ולכן לא הותקן.",
            StoreProblems.InUse => "Windows מתקין עכשיו משהו אחר. נסו שוב בעוד כמה דקות.",
            _ => "ההתקנה לא הצליחה. נסו שוב, ואם זה חוזר — פנו לתמיכה.",
        },
        StoreState.UpdateAvailable => "יש גרסה חדשה",
        StoreState.Installed => "מותקן",
        _ => string.Empty,
    };

    public static string Greeting(int hour) => hour switch
    {
        >= 5 and < 12 => "בוקר טוב",
        >= 12 and < 17 => "צהריים טובים",
        >= 17 and < 22 => "ערב טוב",
        _ => "לילה טוב",
    };

    /// <summary>"יום שלישי, י״ט בטבת תשפ״ז · 29 בדצמבר 2026"</summary>
    public static string Date(DateTime now)
    {
        var hebrew = new CultureInfo("he-IL");
        var plain = now.ToString("d בMMMM yyyy", hebrew);
        var day = now.ToString("dddd", hebrew);
        hebrew.DateTimeFormat.Calendar = new HebrewCalendar();
        return $"{(day.StartsWith("יום", StringComparison.Ordinal) ? day : "יום " + day)}, {now.ToString("d בMMMM yyyy", hebrew)} · {plain}";
    }

    public static string StateWord(CheckState s) => s switch
    {
        CheckState.Ok => "תקין",
        CheckState.Pending => "בבדיקה",
        CheckState.Failed => "לא תקין",
        CheckState.Unsupported => "לא נתמך במחשב זה",
        _ => "טרם נבדק",
    };

    public static string CodeExplanation(string code) => code switch
    {
        "enrolled" or "installed" or "applied" or "enforced" => string.Empty,
        "unauthorized" => "השרת לא מזהה את המכשיר. פנו לתמיכה.",
        "secrets_missing" => "נתוני ההפעלה חסרים. הפעילו מחדש עם קוד הפעלה.",
        "consent_missing" => "חסר אישור מנהל מתוכנת ההתקנה. הריצו שוב את ההתקנה.",
        "unreachable" => "שרת הסינון לא עונה כרגע. מנסה שוב.",
        "edition_unsupported" => "ב-Windows Home אין חסימה מראש של דפדפנים אחרים, אבל כל דפדפן אחר שייפתח נסגר מיד. הסינון בכרום פעיל במלואו.",
        "not_enforced_on_this_windows" => "Windows לא חסם מראש דפדפנים במחשב זה, אבל כל דפדפן אחר שייפתח נסגר מיד. הסינון בכרום פעיל.",
        "chrome_missing" => "Google Chrome לא מותקן, וההתקנה האוטומטית לא הצליחה. מנסה שוב לבד — ודאו שהמחשב מחובר לאינטרנט.",
        "chrome_installing" => "מוריד ומתקין את Google Chrome…",
        "chrome_blocked" => "Chrome עצמו נחסם — פנו לתמיכה.",
        "foreign_applocker_policy" => "במחשב יש כבר מדיניות AppLocker של הארגון. נדרש מנהל מערכת.",
        "applocker_apply_failed" or "error" => "החלת חסימת הדפדפנים נכשלה. מנסה שוב מאוחר יותר.",
        "no_user_session" => "ממתין למשתמש מחובר כדי לבדוק.",
        "not_applied" or "applied_csp" => "מחיל ובודק את ההגדרה.",
        "not_checked" => string.Empty,
        "answers" or "installed_some" => string.Empty,
        "no_chrome_profile_yet" => "הרכיב יותקן לבד ברגע שכרום ייפתח.",
        "not_installed_yet" => "ממתין שכרום יתקין את רכיב הסינון (קורה לבד כשכרום פתוח ומחובר לאינטרנט).",
        "not_installed_in_chrome" => "כרום לא התקין את רכיב הסינון. פתחו את כרום כשהמחשב מחובר לאינטרנט.",
        "no_dns_address" => "כתובת הסינון עדיין לא התקבלה מהשרת. עד אז אתרים לא נפתחים.",
        "no_answer" or "invalid_answer" => "שרת הסינון לא ענה כמו שצריך. מנסה שוב.",
        "refused" => "שרת הסינון לא מזהה את המחשב. פנו לתמיכה.",
        "paused" => string.Empty,
        "not_requested" => "לא הופעל — לפי הבחירה בזמן ההתקנה.",
        "disabled_by_admin" => "כובה על ידי מנהל FilterPhone.",
        "store_not_installed" => "חנות Microsoft לא מותקנת במחשב הזה.",
        "store_closed_on_open" => "ב-Windows הזה החנות לא נחסמת מראש, אבל אם היא נפתחת היא נסגרת מיד.",
        "store_not_blocked" => "החנות עדיין לא חסומה. מנסה שוב.",
        "store_check_failed" => "בדיקת חסימת החנות לא הושלמה. מנסה שוב.",
        _ => string.Empty,
    };

    public static string EnrollError(string? code, string? serverMessage) => code switch
    {
        "invalid_code" => serverMessage ?? "קוד ההפעלה לא תקין או שפג תוקפו.",
        "rate_limited" => "יותר מדי ניסיונות. נסו שוב בעוד כמה דקות.",
        "network" => "אין חיבור לשרת FilterPhone. בדקו את החיבור לאינטרנט ונסו שוב.",
        "already_enrolled" => "המחשב כבר מופעל.",
        "conflict" => "המכשיר כבר רשום. נסו שוב.",
        "bad_request" => "הנתונים שהוזנו לא תקינים.",
        _ => serverMessage ?? "ההפעלה לא הושלמה. נסו שוב או פנו לתמיכה.",
    };

    public static string UpdateStatus(Core.Update.UpdateState state, string? version) => state switch
    {
        Core.Update.UpdateState.UpToDate => "מותקנת הגרסה העדכנית.",
        Core.Update.UpdateState.Checking => "בודק אם יש עדכון…",
        Core.Update.UpdateState.Downloading => version is { Length: > 0 } v ? $"מוריד את גרסה {v} ברקע…" : "מוריד עדכון ברקע…",
        Core.Update.UpdateState.Installing => version is { Length: > 0 } v ? $"מתקין את גרסה {v} — המחשב יתעדכן לבד, בלי לשים לב." : "מתקין עדכון ברקע…",
        Core.Update.UpdateState.Available => version is { Length: > 0 } v
            ? $"יש גרסה חדשה ({v}). לחצו על \"עדכון עכשיו\"."
            : "יש גרסה חדשה. לחצו על \"עדכון עכשיו\".",
        Core.Update.UpdateState.Error => "בדיקת העדכונים לא הצליחה כרגע. ננסה שוב אוטומטית.",
        Core.Update.UpdateState.Disabled => "בדיקת עדכונים אוטומטית לא הוגדרה בגרסה זו.",
        _ => "התוכנה בודקת לבד אם יש גרסה חדשה.",
    };

    public static string RegisterError(string? code, string? serverMessage) => code switch
    {
        "bad_request" => serverMessage ?? "חלק מהפרטים לא תקינים. בדקו ונסו שוב.",
        "rate_limited" => "נשלחו כמה בקשות ברצף. נסו שוב בעוד כמה דקות.",
        "registration_closed" => serverMessage ?? "ההרשמה סגורה כרגע. פנו אלינו לקבלת קוד הפעלה.",
        "already_registered" => "כבר נשלחה בקשה מהמחשב הזה. היא מחכה לאישור.",
        "already_enrolled" => "המחשב כבר מופעל.",
        "conflict" => "המחשב כבר רשום. נסו שוב.",
        "network" => "אין חיבור לשרת FilterPhone. בדקו את החיבור לאינטרנט ונסו שוב.",
        _ => serverMessage ?? "השליחה לא הצליחה. נסו שוב בעוד כמה דקות.",
    };

    public const string ServiceDown =
        "שירות ההגנה של FilterPhone לא עונה. אם זה נמשך, הפעילו מחדש את המחשב או התקינו מחדש.";

    public const string ServiceNotTrusted =
        "התוכנה שעונה במקום שירות ההגנה אינה של FilterPhone. פנו לתמיכה.";

    public static string Ago(DateTimeOffset? t)
    {
        if (t is null)
        {
            return "עדיין לא";
        }
        var age = DateTimeOffset.UtcNow - t.Value;
        if (age.TotalSeconds < 60)
        {
            return "לפני פחות מדקה";
        }
        if (age.TotalMinutes < 60)
        {
            return (int)age.TotalMinutes == 1 ? "לפני דקה" : $"לפני {(int)age.TotalMinutes} דקות";
        }
        return t.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("he-IL"));
    }
}
