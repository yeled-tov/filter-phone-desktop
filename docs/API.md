# שילוב ה-API — FilterPhone Desktop

כל הנתיבים, הסכמות וכללי האימות אומתו ישירות מקוד השרת ב-`yeled-tov/filterphone`
(`server/filterphone/api/app.py`, `service.py`, `security.py`) ומבדיקות השרת,
לא מהנחות. הלקוח הוא `FilterPhone.Core/Api/FilterPhoneApiClient`.

- **בסיס**: `https://api.filterphone.com` (מ-`app/lib/src/config.dart` ומ-
  `settings.py: public_host`). ניתן לדריסה בבנייה: `FpApiBaseUrl`.
- **אימות מכשיר**: `Authorization: Bearer <device token>`.
- **פלטפורמה**: `platform=windows` (השרת מקבל כל מחרוזת ≤20 ושומר אותה כפי שהיא).

## נתיבים שהלקוח משתמש בהם

| נתיב | שיטה | שימוש | שדות שנשלחים |
|---|---|---|---|
| `/v1/enroll` | POST | הפעלה בקוד | `code`, `public_key`, `name`, `platform`, `app_version`, `device_uid` |
| `/v1/transfer` | POST | קוד החלפת מכשיר (קידומת `FPT-`) | `token`, `public_key`, `name`, `platform`, `app_version`, `device_uid` |
| `/v1/device` | GET | מצב המכשיר | — (טוקן) |
| `/v1/device/heartbeat` | POST | דיווח תקופתי | ראו למטה |
| `/v1/articles` | GET | המאמרים של מסך הבית | `rev` (של העותק השמור; כשלא השתנה דבר — חוזר רק `rev`) |

## תשובת ההפעלה (`/v1/enroll`, `/v1/transfer`)

המחשב משתמש ב-`device_id`, `token`, `status`, `level` ו-`level_name`. השרת מחייב `public_key` (מפתח WireGuard) כי
הטלפונים מסתננים ב-VPN שלו; למחשב אין VPN, ולכן הוא שולח מפתח אקראי שאין לו שימוש, ומתעלם מהשדות `vpn` ו-`ca`.

## heartbeat (`/v1/device/heartbeat`)

נשלח מצב בלבד, בלי תוכן אישי: `app_version`, `device_uid`, `policy_version`, `diag_attached`, ו-`windows`
(`mode: "light"` — השם שהשרת נותן למחשב בלי VPN, המצב הכולל, מהדורת Windows, ומצב כל שכבה).

התשובה כוללת את גרסת המדיניות, מרווח הדיווח, ו-`windows`: מה נאכף במחשב (Chrome בלבד, חנות, `block_ads`, אפשרויות
Windows), חנות התוכנות (`app_store`, ‏`store_off`), השהיה, מפתח קוד ההסרה, ו-`dns.template` — כתובת ה-DNS המסנן של המחשב
(`https://api.filterphone.com/dns-query/<id>-<חתימה>`). כתובת אחרת מהצורה הזו, או משרת אחר, נדחית.

## טיפול בשגיאות ובמצבי קצה

- `401` — הטוקן לא מזוהה (המכשיר הוסר בשרת). ההגנה נשארת (fail closed); המשתמש מקבל
  הסבר. `403` — קוד/מכשיר לא פעיל. `409` — מפתח כבר רשום. `429` — הגבלת קצב.
  `5xx`/רשת/timeout — חולף, נשמר ומנסים שוב עם backoff.
- הודעת שגיאה בעברית שהשרת שולח (`{"error": "..."}`) מוצגת למשתמש כפי שהיא.

## בדיקות חוזה

`tests/FilterPhone.Core.Tests/BackendContractTests.cs` מריץ את **קוד השרת האמיתי**
מקומית (`tests/contract/backend_harness.py` מריץ את `yeled-tov/filterphone/server`
בקומיט נעוץ, עם אותם test doubles של השרת). נבדקים: הפעלה תקינה וקוד שגוי, זהות נפרדת לכל מחשב, טוקן לא תקין,
heartbeat, כתובת ה-DNS של המחשב, בקשת הצטרפות, ושהשרת רושם `platform=windows`. הבדיקות
**נכשלות** אם ה-harness לא רץ (לא עוברות בשקט).

## אם נדרש שינוי בשרת

כרגע לא נדרש. אם בעתיד יידרש נתיב lifecycle חסר — יש ליישם אותו בשינוי נפרד ומתוחם
בשרת, עם בדיקות, הגירות אם צריך ודרישת פריסה מתועדת, ולעולם לא לפרוס בשקט לייצור.
