using FilterPhone.Core.Status;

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
        "paused" => "מושהה מהדשבורד.",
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
        Core.Update.UpdateState.UpToDate => "מותקנת הגרסה העדכנית. FilterPhone בודק עדכונים לבד ומתקין אותם ברקע.",
        Core.Update.UpdateState.Checking => "בודק אם יש עדכון…",
        Core.Update.UpdateState.Downloading => version is { Length: > 0 } v ? $"מוריד את גרסה {v} ברקע…" : "מוריד עדכון ברקע…",
        Core.Update.UpdateState.Installing => version is { Length: > 0 } v ? $"מתקין את גרסה {v} — המחשב יתעדכן לבד, בלי לשים לב." : "מתקין עדכון ברקע…",
        Core.Update.UpdateState.Available => version is { Length: > 0 } v
            ? $"יש גרסה חדשה ({v}). בגרסה הזו ההתקנה האוטומטית כבויה (הקובץ לא חתום) — הורידו אותה מדף ההורדות."
            : "יש גרסה חדשה. הורידו אותה מדף ההורדות.",
        Core.Update.UpdateState.Error => "בדיקת העדכונים לא הצליחה כרגע. ננסה שוב אוטומטית.",
        Core.Update.UpdateState.Disabled => "בדיקת עדכונים אוטומטית לא הוגדרה בגרסה זו.",
        _ => "בודק עדכונים אוטומטית ברקע.",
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
            return $"לפני {(int)age.TotalMinutes} דקות";
        }
        return t.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("he-IL"));
    }
}
