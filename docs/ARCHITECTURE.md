# ארכיטקטורה — FilterPhone Desktop

## מטרה

סינון ב-Google Chrome על Windows, דרך השרת הקיים של FilterPhone (אותו API, אותן רשימות סינון, אותו דשבורד), בלי VPN:
המחשב גולש ישירות, מהר, וגם מחשב חלש לא מרגיש.

## התרשים הכולל

```
משתמש (Google Chrome בלבד: AppLocker / שומר הדפדפנים)
  │
  ├─ כתובות אתרים ──▶ DNS מוצפן (DoH) של Chrome — במדיניות, בלי נפילה ל-DNS של הספק
  │                     https://api.filterphone.com/dns-query/<id>-<חתימה>
  │                     ▼ fp-api בודק את החתימה ומעביר ל-AdGuard (לקוח fpw<id>)
  │                     אתר חסום → 0.0.0.0 → Chrome נכשל מיד
  ├─ תמונות ─────────▶ התוסף של FilterPhone בתוך Chrome (שואל את השרת לפי כתובת; גיבוי — במחשב)
  └─ פרסומות ────────▶ התוסף AdBlocker Ultimate
```

- **שני התוספים מותקנים במדיניות** (`ExtensionInstallForcelist`) מהחנות של Chrome: Chrome מוריד אותם לבד, ובמסך
  התוספים אין כפתור הסרה או כיבוי.
- **אין רגע בלי סינון:** עד ש-Chrome התקין את סינון התמונות ויש למחשב כתובת DNS, Chrome לא פותח אף אתר
  (`URLBlocklist` = `*`, ראו `Policy/BrowsingHold`). הורדת התוספים עובדת גם אז.
- **Chrome שכבר פתוח:** הוא קורא מדיניות מחדש רק כל 15 דקות, או כש-Windows מודיע על רענון — ו-Windows מודיע רק במחשב
  שיש בו מדיניות מקומית משלו (נמדד ב-Windows 11, Server 2022 ו-Server 2025). לכן כשהסינון מתחיל וכשתוסף הסינון מוכן,
  השירות מבקש רענון (`Policy/ChromePolicyRefresh`), ואם Windows לא הודיע — סוגר את Chrome בצורה מסודרת (Restart Manager)
  ופותח אותו עם אותן לשוניות (`Policy/ChromeRestart`). לפני הראשון מופיעה הודעה עם דקה לסיים כתיבה.
- **חוסם הפרסומות** מותקן אחרי שהסינון עובד, כל עוד "חסימת פרסומות" דלוקה בדשבורד. אתר בלי חסימה — מהתוסף עצמו.
- **חסימות מהדשבורד** (אתרים חסומים למכשיר, רשימות הסינון הגלובליות, חיפוש בטוח) חלות דרך AdGuard
  כמו בטלפון, בתוך כדקה.
- **השהיה מהדשבורד:** הגדרות Chrome יורדות, תוסף הסינון נשאר מותקן אבל עומד בצד (`paused`), והכול חוזר לבד.
- **שדרוג מגרסה עם VPN (עד 0.9):** חסימת הרשת הישנה מוסרת ראשונה, כדי שהמחשב לא יישאר בלי אינטרנט; אחריה המנהרה,
  תעודת הסינון ו-WireGuard (`Legacy/OldVpn` וההתקנה).

## רכיבי הקוד (C# / .NET 10)

### FilterPhone.Core — לוגיקה חוצת-פלטפורמה (נבדקת בכל מערכת הפעלה)
- `Api/FilterPhoneApiClient` — לקוח ה-API: `/v1/enroll`, `/v1/transfer`,
  `/v1/device`, `/v1/device/heartbeat`.
  החוזים אומתו מול `server/filterphone/api/app.py` ו-`service.py`.
- `Policy/` — בניית מדיניות AppLocker ומדיניות Chrome במכונה, וזיהוי Chrome שהופעל בלי הסינון שלו.
- `Status/ProtectionEvaluator` — הפיכת בדיקות השכבות למצב כולל אחד וישר.
- `Store/StoreCatalog` — רשימת התוכנות של החנות (ראו "חנות התוכנות"). `Articles/` — המאמרים, ומי מהם של היום.
- `Ipc/IpcProtocol`, `Support/`, `Util/Redactor`, `Diagnostics/`.

### FilterPhone.Service — השירות המורשה (LocalSystem)
כל שינוי במחשב נעשה כאן, אף פעם לא ב-UI:
- `Policy/FilterExtensionEnforcer`, `Policy/AdBlockEnforcer` — שני התוספים.
- `Policy/SecureDnsEnforcer` — ה-DNS המסנן, ובלי גלישה בסתר, אורח ופרופיל חדש.
- `Policy/BrowsingHold`, `Policy/ChromePolicyRefresh` — ראו למעלה.
- `Legacy/OldVpn` — מסיר מה שגרסאות ה-VPN השאירו.
- `Policy/ChromeOnlyEnforcer` + `LaunchProbe` — אכיפת Chrome-בלבד ואימות אמיתי.
- `Policy/BrowserWatchdog` — סוגר מיד כל דפדפן חסום שנפתח, ואת חנות Microsoft אם נבחרה חסימתה (מקביל ל"מגן" באנדרואיד; האכיפה הראשית ב-Home). סוגר גם Chrome שהופעל עם מתג שמכבה את הסינון (למשל `--disable-extensions`).
- `Policy/AppxPolicyCheck` — שואל את מנוע AppLocker של Windows איך המדיניות מחליטה על אפליקציה ארוזה מותקנת.
- `Engine/ProtectionEngine` — לולאת ההגנה: מיישרת כל שכבה, עם backoff חסום.
- `Ipc/PipeServer` — Named Pipe עם ACL מצמצם ומערכת פקודות קבועה.
- `Store/AppStore`, `Store/SiteApps` — החנות. `Infrastructure/ArticleStore` — המאמרים מהשרת, שמורים גם בלי אינטרנט.
- מצבי שורת פקודה: `--cleanup`, `--remove-network-lock`, `--status`,
  `--verify`, `--diagnostics`, `--enroll`, `--removal-status`, `--authorize-removal CODE`.
- `Infrastructure/Choices` — מה נאכף בפועל: הסכמת ההתקנה וגם ההגדרה מהדשבורד.
- `Infrastructure/RemovalGate` + `Core/Removal/RemovalCode` — קוד הסרה מהדשבורד.

### FilterPhone.App — הממשק בעברית (משתמש רגיל, בלי מנהל)
WPF עם `FlowDirection=RightToLeft`, מודע-DPI לכל מסך. מדבר עם השירות דרך ה-pipe
בלבד, ומוודא שהצד השני הוא ה-`FilterPhone.Service.exe` המותקן.

אותו עיצוב של אפליקציית הטלפון (`theme.dart`, `glass.dart`): סרגל בצד עם הדפים, ובמסך הבית — טבעת ההגנה, המאמר היומי
והשבועי (אותם מאמרים ואותו חישוב של הטלפון) וקיצורים. בלי צללים וטשטוש, כי Windows מצייר אותם לאט במחשב בלי כרטיס מסך.

## חנות התוכנות

מחליפה את חנות Microsoft החסומה. הרשימה קבועה בקוד (`StoreCatalog`): לכל תוכנה — מאיפה מורידים, מי חייב לחתום עליה
ואיך מתקינים בשקט. השרת לא יכול להוסיף תוכנה; הוא רק אומר אם החנות פתוחה במחשב (`app_store`) ואילו אתרים חסומים בו
ולכן לא מוצעים (`store_off`).

- **תוכנות** (Office, ‏LibreOffice, ‏Adobe Reader, ‏Zoom, ‏Google Drive) — ההתקנה יורדת מהיצרן ב-HTTPS לתיקייה של מנהלים
  בלבד, Windows מאמת את החתימה ואת שם היצרן, ורק אז השירות מריץ אותה בשקט. לכן לא צריך סיסמת מנהל. אחת בכל פעם.
  Office, ‏Reader, ‏Zoom ו-Drive מעדכנים את עצמם מהיצרן; ל-LibreOffice (ול-Reader) מופיע בחנות כפתור "עדכון" כשיש
  גרסה חדשה.
- **אתרים כתוכנה** (ChatGPT, ‏Gmail, ‏WhatsApp, ‏Office באינטרנט, ספריא…) — דרך המדיניות `WebAppInstallForceList` של Chrome:
  חלון וסמל משלהם, תמיד בגרסה האחרונה, ומסוננים כמו כל אתר. Chrome פתוח מוסיף את הסמל בשולחן העבודה תוך עד 15 דקות;
  "פתיחה" בחנות עובדת מיד. בהסרת FilterPhone הם נמחקים, ורשומות של אחרים במדיניות הזו לא נוגעים בהן.

הבדיקה `store.yml` מתקינה כל תוכנה באמת, על Windows נקי, בכל שינוי בחנות.

**להוסיף תוכנה**: שורה ב-`StoreCatalog`, צבע וציור ב-`Texts.StoreLook`; לאתר — גם ב-`STORE_SITES` בשרת (`api/pchome.py`);
לתוכנה — גם ב-`store.yml`. לא מוסיפים: תוכנות שלא חתומות, תוכנות שליטה מרחוק, דפדפנים ומשחקים.

## מחזור ההפעלה (enrollment)

מבוסס על זרימת ההפעלה בקוד של האפליקציה הקיימת
(`app/lib/src/app_controller.dart` → `/v1/enroll`):

1. השירות שולח ל-`/v1/enroll` את קוד ההפעלה, `platform=windows`, שם המחשב ומזהה התקנה אקראי. (קוד בקידומת
   `FPT-` → `/v1/transfer`.)
2. התשובה: טוקן מכשיר, שנשמר מוצפן ב-DPAPI (רק SYSTEM מפענח).
3. בדיווח הראשון המחשב מקבל את כתובת ה-DNS שלו ואת ההגדרות מהדשבורד, והסינון נכנס לפעולה.

אין המצאת נתיבים: כל קריאה היא נתיב קיים ומאומת מהשרת.

## אימות

"מוגן" (`Protected`) מוחזר רק כש**כל** השכבות תקינות וה**אימות טרי** (עד שעתיים):

| שכבה | כיצד מאומתת |
|---|---|
| `secure_dns` | ההגדרה במקום ב-Chrome + שאלה אמיתית דרך הכתובת של המחשב, כל 5 דקות |
| `chrome_extension` | ההתקנה הכפויה במקום, והתוסף מותקן בפרופילים של Chrome — כל דקה |
| `chrome_only` | בדיקת הרצה: Chrome מורשה, Edge/נייד נחסמים |
| `chrome_policy` | מדיניות Chrome במכונה הוחלה |
| `store_block` | כלל החנות הוחל + `Test-AppLockerPolicy` קובע שחבילת החנות נחסמת + אכיפת AppLocker הוכחה (או "לא התבקש") |

קריאת API מוצלחת **אינה** מוכיחה סינון. כל שכבה נבדקת לבדה.

## עמידות

- לולאת הגנה כל 15 שניות (כל 5 כשהגלישה ממתינה לתוסף), ומיד אחרי שינוי רשת / יציאה משינה / בקשת משתמש.
- כל פעולה מתקנת עוברת דרך backoff חסום (5ש' → 15ד') — בלי לולאה שמרוקנת סוללה.
- חריג בשלב אחד נרשם וממשיך; לעולם לא מפיל את השירות ולא "פותח" את הגלישה.
- אחרי אתחול: ההגדרות של Chrome קבועות ב-Registry ולא תלויות בשירות; השירות מתחיל אוטומטית (start=auto)
  עם restart-on-failure.
- כשל של השרת: אין תשובות DNS, ולכן אתרים לא נפתחים ב-Chrome (fail closed) עד שהוא חוזר.
