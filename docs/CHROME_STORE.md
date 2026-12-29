# פתיחת חשבון בחנות של כרום והעלאת רכיב הסינון

למה זה צריך: ב-Windows, כרום מסכים להתקין תוסף אוטומטית (בלי שהלקוח יעשה כלום) רק אם התוסף נמצא
בחנות של כרום. נפרסם אותו כ**"לא רשום" (Unlisted)** — הוא לא יופיע בחיפוש, רק מי שיש לו את הקישור יגיע אליו,
ותוכנת FilterPhone תתקין אותו לבד במחשבים של הלקוחות.

> הכתובות והכפתורים כאן לפי התיעוד הרשמי של גוגל (developer.chrome.com/docs/webstore). אם המסך אצלך בעברית,
> הכפתורים נמצאים באותם מקומות, רק בתרגום.

---

## חלק א׳ — פתיחת החשבון (עושים פעם אחת, כ-15 דקות)

### שלב 1: חשבון Gmail לעסק
מומלץ חשבון Gmail **נפרד** לעסק (למשל `filterphone.store@gmail.com`), כי את כתובת המייל של חשבון המפתח
**אי אפשר לשנות אחר כך**. אם אין — פותחים ב-https://accounts.google.com/signup

### שלב 2: אימות דו-שלבי (חובה — בלי זה גוגל לא נותנת לפרסם)
1. נכנסים (מחוברים לחשבון מהשלב הקודם) ל: https://myaccount.google.com/signinoptions/two-step-verification
2. לוחצים **Turn on 2-Step Verification** (או "הפעלה של אימות דו-שלבי").
3. מקלידים מספר טלפון ← מקבלים קוד ב-SMS ← מקלידים אותו ← **Turn on**.

### שלב 3: הרשמה כמפתח ותשלום
1. נכנסים ל: https://chrome.google.com/webstore/devconsole
2. אם מבקשים — מתחברים עם אותו חשבון Gmail.
3. נפתח מסך הרשמה: מסמנים את התיבה שמסכימה ל**הסכם המפתחים ולמדיניות** (Developer Agreement).
4. לוחצים על כפתור התשלום ומשלמים בכרטיס אשראי **תשלום חד-פעמי** (שנים רבות זה 5 דולר; הסכום המדויק
   מופיע על המסך). זהו — אחרי התשלום המסך הזה לא חוזר.

### שלב 4: פרטי החשבון (בתפריט מימין/משמאל: **Account**)
1. **Publisher name** (שם המפרסם, חובה): `FilterPhone`
2. **Email** ← לוחצים **Add email** / **Verify email** ← נכנסים למייל ולוחצים על הקישור שגוגל שלחה.
3. **Trader / Non-Trader** (חובה לכל מפתח, בגלל חוק אירופאי): מכיוון ש-FilterPhone הוא עסק — בוחרים
   **Trader**. מבקשים: שם משפטי, טלפון (מקבלים קוד ב-SMS ומקלידים) וכתובת.
   **שים לב:** הפרטים האלה מוצגים לציבור בתחתית דף התוסף — עדיף טלפון וכתובת של העסק.
4. לוחצים **Save changes** (שמירה) בתחתית העמוד.

**כשסיימת את חלק א׳ — תכתוב לי "פתחתי חשבון".** אני מכין את קובץ התוסף, התמונות והטקסטים, ואז עוברים לחלק ב׳.

---

## חלק ב׳ — העלאת התוסף (אחרי שאני שולח לך את הקובץ `filterphone-chrome.zip`)

1. https://chrome.google.com/webstore/devconsole ← כפתור **Add new item** (הוספת פריט חדש).
2. **Choose file** ← בוחרים את `filterphone-chrome.zip` ← **Upload**. (לא לפתוח את ה-zip — מעלים אותו כמו שהוא.)
3. נפתח דף התוסף עם לשוניות בצד: **Package**, **Store listing**, **Privacy**, **Distribution**.

### לשונית Store listing
- **Description** (תיאור) — להעתיק:
  ```
  FilterPhone לכרום — סינון תמונות, סרטונים ואתרים.
  תמונות נבדקות לפני שהן מוצגות, לפי רמת הסינון שנבחרה: כל תמונה של אישה מוסתרת, או רק תמונות לא צנועות.
  סרטון מיטשטש כשמופיעה בו אישה, והקול ממשיך. אפשר לבחור אילו אתרים נפתחים.
  איך זה עובד: כתובות התמונות שבדף נשלחות לשרת של FilterPhone, והוא מחזיר אם להציג אותן. תמונה שהשרת לא יכול
  לבדוק נבדקת במחשב עצמו. סרטונים נבדקים רק במחשב. אם נבחרה רמת גלישה, נשלח גם שם האתר שנפתח.
  הכתובות לא נשמרות בשרת ולא משמשות לשום דבר אחר.
  התוסף הוא חלק משירות הסינון FilterPhone למחשב, ומותקן ומנוהל על ידי תוכנת FilterPhone — אין צורך להתקין אותו ידנית.
  מידע ותמיכה: https://www.filterphone.com
  ```
- **Category** (קטגוריה): **Tools** (כלים). אם אין — **Privacy & Security**.
- **Language** (שפה): **Hebrew** (עברית).
- **Store icon** (128×128): הקובץ `icon128.png` שאני שולח.
- **Screenshots** (לפחות אחת, 1280×800): הקבצים `screenshot-1.png` שאני שולח.
- **Homepage URL**: `https://www.filterphone.com` · **Support URL**: `https://www.filterphone.com`
- **Save draft** (שמירת טיוטה) למעלה.

### לשונית Privacy
- **Single purpose description** — להעתיק:
  ```
  Filters web content for users of the FilterPhone filtering service: hides images and videos of women or immodest content, and opens only the websites allowed by the filtering level chosen for this computer.
  ```
- **Permission justification** — לכל הרשאה להעתיק:
  - **storage**: `Reads the settings that the FilterPhone program on this computer sets (filtering level, videos, browsing level, pause) and keeps the last settings.`
  - **unlimitedStorage**: `Keeps the results of images that were already checked, so that a page opened again shows its images at once.`
  - **offscreen**: `Runs the on-device image recognition models in a background document, so pages stay fast.`
  - **alarms**: `Checks once a minute whether the filtering settings of this computer were changed in the FilterPhone dashboard.`
  - **scripting**: `Starts the filter in tabs that were already open when the extension was installed or updated.`
  - **tabs**: `Shows the block page in a tab whose site is not allowed by the chosen filtering level, and applies changed settings to open tabs.`
  - **Host permission** (`<all_urls>`): `The filter has to check the images and videos of every page the user opens, before they are shown. Image addresses are sent to the FilterPhone server, which returns whether to show the image; images it cannot check are analysed on the computer.`
- **Are you using remote code?** ← **No, I am not using remote code**.
- **Data usage** — מסמנים **שני** סוגים:
  - **Website content** (כתובות התמונות שבדף)
  - **Web history** (שם האתר שנפתח, כשנבחרה רמת גלישה)

  את כל השאר לא מסמנים. למטה מסמנים את **שלוש** תיבות ההצהרה (לא מוכרים את המידע, לא משתמשים בו למטרה אחרת, ולא
  לבדיקת אשראי).
- **Privacy policy URL**: `https://www.filterphone.com/privacy` — לפני השליחה צריך להוסיף לדף הזה את הקטע שב
  "נוסח לדף הפרטיות" למטה. גוגל בודקת שהדף מתאר את מה שהתוסף שולח.
- **Save draft**.

### לשונית Distribution
- **Visibility** ← **Unlisted** (לא רשום).
- **Regions** ← להשאיר **All regions**.
- **Save draft**.

### שליחה לבדיקה
1. למעלה: **Submit for review** ← בחלון שנפתח להשאיר את הסימון של פרסום אוטומטי אחרי האישור ← **Submit**.
2. הבדיקה של גוגל לוקחת בדרך כלל כמה ימים (לפעמים עד כמה שבועות; תוסף שבודק תמונות בכל האתרים נבדק יותר).
   התשובה מגיעה למייל.
3. **תשלח לי את הקישור לתוסף** (מופיע בדף התוסף, נראה כמו
   `https://chromewebstore.google.com/detail/.../<32 אותיות>`). לפי הקישור הזה אני מחבר את תוכנת FilterPhone
   שתתקין את הסינון לבד אצל הלקוחות ותסיר אותו בהסרת ההתקנה.

---

## העלאה אוטומטית לחנות (מגדירים פעם אחת, כ-10 דקות)

אחרי ההגדרה, כל גרסה חדשה של התוסף שנכנסת לענף הראשי עולה לחנות ונשלחת לבדיקה לבד (`extension/publish.mjs`). גוגל
עדיין בודקת כל גרסה, ואחרי האישור היא מגיעה למחשבים לבד. הכול עם **אותו חשבון Gmail** של דף המפתחים.

1. **פרויקט בגוגל:** https://console.cloud.google.com/projectcreate ← בשם כותבים `filterphone-store` ← **Create**.
2. **הפעלת ה-API:** בשורת החיפוש למעלה כותבים `Chrome Web Store API` ← בוחרים אותו ← **Enable**.
3. **חשבון שירות:** https://console.cloud.google.com/iam-admin/serviceaccounts ← בוחרים את הפרויקט ←
   **Create service account** ← בשם כותבים `store-upload` ← **Done** (בלי לבחור הרשאות). ברשימה מופיעה כתובת
   שנגמרת ב-`iam.gserviceaccount.com` — מעתיקים אותה.
4. **המפתח:** לוחצים על הכתובת הזאת ← לשונית **Keys** ← **Add key** ← **Create new key** ← **JSON** ← **Create**. יורד קובץ.
5. **חיבור לחנות:** https://chrome.google.com/webstore/devconsole ← **Account** ← מוסיפים את הכתובת משלב 3 במקום של
   ה-service account ושומרים. באותו אזור (**Publisher ← Settings**) מופיע **Publisher ID** — מעתיקים.
6. **הסודות ב-GitHub:** https://github.com/yeled-tov/filter-phone-desktop/settings/secrets/actions ← **New repository secret**,
   פעמיים:
   - שם `CHROME_STORE_KEY`, ובתוכן: כל מה שכתוב בקובץ משלב 4 (פותחים בפנקס רשימות, מסמנים הכול, מעתיקים).
   - שם `CHROME_STORE_PUBLISHER`, ובתוכן: ה-Publisher ID משלב 5.
7. מוחקים את הקובץ משלב 4 מהמחשב. **לא שולחים אותו לאף אחד, גם לא בצ'אט.** המפתח יכול להעלות גרסאות של התוסף, ולכן אם
   הוא דלף — מוחקים אותו באותו מסך **Keys**.

טקסטים, צילומי מסך, הרשאות חדשות ופרטיות עדיין משנים בדף המפתחים עצמו.

## עדכון גרסה ידני (התוסף כבר בחנות)

1. https://chrome.google.com/webstore/devconsole ← לוחצים על **FilterPhone**.
2. לשונית **Package** ← **Upload new package** ← בוחרים את `filterphone-chrome.zip`.
3. **Submit for review**. את הטקסטים והפרטיות משנים רק כשהגרסה מוסיפה הרשאה או שולחת מידע אחר (אז זה כתוב כאן).
4. במחשבים של הלקוחות התוסף מתעדכן לבד אחרי האישור, בדרך כלל תוך כמה שעות. אין מה להתקין.

**איך יודעים שגוגל אישרה?** גוגל לא תמיד שולחת מייל על אישור. בדף ה-devconsole הסטטוס של FilterPhone הוא
**Published** ומספר הגרסה הוא החדש; ובמחשב, ב-`chrome://extensions`, מופיע אותו מספר גרסה. גרסה שלא אושרה לא מגיעה למחשבים.

## נוסח לדף הפרטיות (`https://www.filterphone.com/privacy`)

```
סינון למחשב — התוסף FilterPhone בכרום
כדי לסנן תמונות, התוסף שולח לשרת של FilterPhone את כתובות התמונות שבדפים שנפתחים. השרת מוריד את התמונה, בודק אם
להציג אותה לפי רמת הסינון ומחזיר תשובה. אם נבחרה רמת גלישה, נשלח גם שם האתר שנפתח (בלי כתובת הדף ובלי תוכנו),
וכך גם לסינון האתרים (DNS). כתובות התמונות אינן נשמרות: בשרת נשמרת ליממה רק תוצאת הבדיקה, תחת קוד שאי אפשר לשחזר
ממנו את הכתובת ובלי קשר למשתמש. תמונות שהשרת לא יכול לבדוק, וכל הסרטונים, נבדקים במחשב עצמו ולא נשלחים.
המידע משמש רק לסינון. הוא לא נמכר, לא מועבר לאחרים ולא משמש לפרסום.
```
