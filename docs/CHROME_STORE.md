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
  FilterPhone לכרום — סינון תמונות ישירות במחשב.
  כל תמונה מוצגת מטושטשת עד שנבדקה, ותמונות של נשים מוסתרות. הבדיקה נעשית כולה במחשב עצמו:
  שום תמונה וכתובת אתר לא נשלחות החוצה, ולכן זה מהיר ושומר על הפרטיות.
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
  Hides images of women on web pages, analysed on the computer itself, for users of the FilterPhone filtering service.
  ```
- **Permission justification** — לכל הרשאה להעתיק:
  - **storage**: `Reads the settings that the FilterPhone program on this computer sets (pause, video blocking).`
  - **offscreen**: `Runs the on-device image recognition models in a background document, so pages stay fast.`
  - **Host permission** (`<all_urls>`): `Checks the images on every page the user opens: the image is fetched and analysed on the computer; nothing is sent anywhere.`
- **Are you using remote code?** ← **No, I am not using remote code**.
- **Data usage**: **לא** מסמנים אף סוג מידע (התוסף לא אוסף כלום), ומסמנים את **שלוש** תיבות ההצהרה למטה.
- **Privacy policy URL**: `https://www.filterphone.com/privacy`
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
