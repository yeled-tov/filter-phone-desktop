# FilterPhone Desktop

סינון אינטרנט ל-Windows 10/11 (x64), בתוך **Google Chrome** ובלי VPN — המחשב גולש ישירות, במהירות מלאה:

- **תמונות** — תוסף FilterPhone ל-Chrome שולח את כתובת התמונה לבדיקה בשרת, כמו בטלפון; כשהשרת לא עונה — בודק במחשב עצמו.
- **אתרים** — Chrome שואל רק את שרת ה-DNS המסנן של FilterPhone, בכתובת אישית לכל מחשב.
- **פרסומות** — התוסף AdBlocker Ultimate (גם ביוטיוב). מכבים אותו באתר מסוים מתוך התוסף עצמו.
- **יוטיוב** — פתוח, חסום, או רק הערוצים המאושרים של FilterPhone.
- **חנות תוכנות** — במקום חנות Microsoft החסומה: Office,‏ ChatGPT,‏ Zoom ועוד, בלחיצה אחת, ישירות מהיצרן.
- **אין דרך מסביב למשתמש רגיל** — את התוספים אי אפשר להסיר או לכבות, דפדפנים אחרים חסומים, ועד שסינון
  התמונות מותקן Chrome לא פותח אתרים.

> התוכנה מתחברת לשרת FilterPhone האמיתי (`https://api.filterphone.com`). "מוגן" מוצג רק אחרי שכל שכבה
> נבדקה בנפרד ועברה.

מבנה הקוד, מה נבדק ומה עדיין מוגבל — בהמשך ובמסמכים שתחת [`docs/`](docs/).

## הורדה והתקנה

1. הורידו את `FilterPhone-Desktop-Setup.exe` מ-[Releases](../../releases)
   (או מ-Actions → הרצה אחרונה → Artifacts, לבנייה שלא פורסמה).
2. אמתו את ה-SHA‑256 מול הקובץ `FilterPhone-Desktop-Setup.exe.sha256`:
   ```powershell
   (Get-FileHash .\FilterPhone-Desktop-Setup.exe -Algorithm SHA256).Hash
   ```
3. הריצו את ההתקנה ואשרו את בקשת ההרשאות של Windows (UAC).
4. קראו מה התוכנה עושה ואשרו (Chrome בלבד, חסימת חנות Microsoft).
5. בסיום ההתקנה ייפתח החלון: **"הצטרפות לשירות"** (פרטים, רמת סינון ומה לחסום — כמו באפליקציה
   לטלפון; הבקשה מגיעה לאישור בדשבורד, ואחרי האישור המחשב מתחבר לבד), או **"יש לי קוד הפעלה"**.
6. החלון יראה את ההפעלה של כל שכבת הגנה עד שהמצב יהפוך ל**"ההגנה פעילה ומאומתת"**.

מרגע זה מתעדכנים **מתוך התוכנה**: כשיש גרסה חדשה מופיע בה הכפתור "עדכון עכשיו", והיא מורידה, בודקת ומתקינה
אותה בעצמה. ההרשמה וההגדרות נשמרות. ראו `docs/INSTALL.md` (שם גם: איך מוציאים גרסה חדשה).

אין צורך לפתוח PowerShell, לערוך את הרישום או להריץ כמה מתקינים. אין התקנה שקטה
"בלי UAC" — Windows דורש אישור מנהל להתקנת שירות, וזה לגיטימי.

## מה בונים ואיך (GitHub Actions)

כל דחיפה אמורה לבנות ולבדוק הכול על Windows runner:
`Actions → Build FilterPhone Desktop`.

הבנייה כוללת בדיקת פורמט, בנייה עם
אזהרות-כשגיאות, בדיקות יחידה, **בדיקות חוזה מול קוד השרת האמיתי**, בדיקות Windows
(מדיניות Chrome ו-**Chrome אמיתי**, DPAPI, AppLocker), SBOM, בניית ה-EXE, והתקנה והסרה מלאות
מקצה לקצה. לפרסום גרסה: תג `vX.Y.Z` יוצר Release
עם `FilterPhone-Desktop-Setup.exe`.

פרטים: [docs/RELEASE.md](docs/RELEASE.md).

## ארכיטקטורה בקצרה

| רכיב | תפקיד |
|---|---|
| `FilterPhone.Service` (LocalSystem) | כל פעולה מורשית: ההגדרות והתוספים של Chrome, הגבלת הדפדפנים והחנות, האימות, ה-IPC |
| `FilterPhone.App` (משתמש רגיל, בלי מנהל) | הממשק בעברית; מדבר עם השירות דרך Named Pipe מאובטח בלבד |
| `FilterPhone.Core` | לוגיקה חוצת-פלטפורמה: לקוח ה-API, בוני המדיניות, מצב ההגנה |
| `extension/` | תוסף סינון התמונות ל-Chrome |

התרשים המלא, גבולות האבטחה ומודל האיום: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md),
[docs/SECURITY.md](docs/SECURITY.md).

## מה מוכיח שהסינון עובד

החלון וה-API לא מספיקים כהוכחה. השירות בודק כל שכבה בנפרד
([docs/ARCHITECTURE.md#verification](docs/ARCHITECTURE.md#אימות)):

- **DNS מסנן** — ההגדרה במקום ב-Chrome, ושאלה אמיתית לכתובת של המחשב נענית.
- **תוסף הסינון** — ההתקנה הכפויה במקום, והתוסף באמת מותקן בפרופילים של Chrome.
- **Chrome בלבד** — בדיקת הרצה אמיתית בהקשר המשתמש: Chrome מורשה, Edge ודפדפן
  נייד נחסמים ע"י Windows.

## מגבלות שחשוב להכיר

- **רק Chrome מסונן** — אפליקציות אחרות במחשב (וואטסאפ, משחקים) גולשות בלי סינון.
- **Windows Home**: אין AppLocker — הסינון ב-Chrome פועל במלואו, ודפדפן אחר לא נחסם מראש אלא נסגר
  מיד כשהוא נפתח. התוכנה מציגה זאת כמגבלה.
- **מנהל מקומי**: משתמש עם הרשאות מנהל מלאות יכול בסופו של דבר לעצור או להסיר כל
  תוכנה. ההגנה החזקה מיועדת לחשבון יומי מסוג משתמש רגיל ([docs/SECURITY.md](docs/SECURITY.md)).
- רשימת המגבלות המלאה: [docs/LIMITATIONS.md](docs/LIMITATIONS.md).

## פיתוח ובדיקות

```bash
dotnet test tests/FilterPhone.Core.Tests --filter "Category!=Contract"   # כל מערכת הפעלה
```

בדיקות החוזה מול השרת האמיתי ובדיקות Windows (Chrome/DPAPI/AppLocker) רצות ב-CI על
Windows. הוראות מלאות: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## חתימת קוד

הבנייה חותמת את ה-EXE ואת ההתקנה רק כשסופק אישור חתימה אמיתי ב-secrets של CI
(`CODE_SIGN_PFX_BASE64`, `CODE_SIGN_PASSWORD`). בלי אישור — הבנייה מצליחה אך
ללא חתימה. חתימה לבדה לא מבטיחה הורדה בלי אזהרת SmartScreen; מוניטין נצבר עם הזמן
([הנחיות Microsoft](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)).

## רישיונות

.NET — MIT. AdBlocker Ultimate (AdAvoid Ltd) הוא תוסף עצמאי ש-Chrome מתקין מהחנות שלו. פירוט מלא ב-SBOM
(`sbom.cdx.json`, CycloneDX) וב-`THIRD-PARTY-NOTICES.txt` שמותקנים עם התוכנה.
