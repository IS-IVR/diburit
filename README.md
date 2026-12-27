# דיבורית — ניהול שיחות והעברת קבצים בקול

יישום Windows בעברית שמחבר טלפון Bluetooth למחשב, מאפשר ניהול שיחות מהמחשב, ומיועד להרחבה להעברת קבצים דרך שמע השיחה.

הפרויקט נוצר במאגר GitHub עצמאי. שכבת שיחות Windows מבוססת על רכיב HFP של פרויקט **דיבורית** המקורי מאת **@YAHBDK**, ברישיון Apache 2.0, תוך שמירת הקרדיט והרישיון. פרטי המקור והשינויים נמצאים ב־third_party/YAHBDK/UPSTREAM.md.

## מה כבר נמצא במאגר

- ממשק WPF עברי RTL.
- איתור טלפונים מצומדים באמצעות Windows PhoneLineTransport APIs.
- רישום רכיב AppX עם יכולות Windows הנדרשות לטיפול בשיחות.
- חיבור וניתוק מהטלפון, חיוג, מענה וסיום שיחה.
- קבלת אירועי מצב מהטלפון, מעקב חיבור מחדש וניתוב שמע דרך Windows.
- הקלטת שיחה לקובץ WAV בעזרת רכיב ההקלטה המקורי.
- כלי PBAP/OBEX לקריאת אנשי קשר ויומן שיחות דרך Bluetooth (שכבת הגשר קיימת; ממשק אנשי קשר עדיין בפיתוח).
- בדיקות יחידה למנתח הודעות HFP ול־framing של שורות RFCOMM.
- GitHub Actions לבנייה ובדיקות ב־Windows.

## מה עדיין לא הושלם

- חיבור מלא של אנשי קשר, היסטוריית שיחות, שיחה ממתינה, DTMF והשתקת מיקרופון לממשק.
- זרם PCM חי ונפרד המיועד למודם נתונים. Recorder.cs הוא מקליט WAV ולא ממשק מודם.
- קידוד ופענוח מלאים ותואמים של פרוטוקול Titanium.
- העברת נתונים דרך שיחה אמיתית ובדיקות מול טלפונים ומתאמי Bluetooth שונים.

**אין כרגע אפשרות להעביר קבצים דרך שיחת טלפון מתוך הממשק.** כפתור ההעברה לא יופעל עד להשלמת מודם תואם והוכחת נתיב שמע נכנס ויוצא.

## דרישות מערכת

- Windows 11 x64, build 22000 ומעלה. רכיב Windows Calls שבו משתמש הגשר דורש build 20348 ומעלה; ההפעלה המיועדת והבדיקות הראשונות הן Windows 11.
- מתאם Bluetooth Classic וטלפון התומך בדיבורית Bluetooth.
- .NET 10 SDK.
- PowerShell ו־Windows WinMetadata תחת %WINDIR%\System32\WinMetadata.

בהפעלה הראשונה צריך לאפשר Developer Mode כדי לרשום את רכיב AppX ללא חתימת חנות. Windows עשוי לבקש גם אישור גישה לשיחות ולטלפון.

## בנייה

ב־PowerShell, מתיקיית המאגר:

    .\build.ps1

הסקריפט:
1. מבצע restore לפתרון.
2. בונה את HfpBridge.exe ואת Voice.exe באמצעות Windows WinMetadata.
3. בונה את יישום WPF.
4. מריץ בדיקות יחידה.

הפלט נמצא ב־src/Diburit.App/bin/Release/net10.0-windows10.0.20348.0/.

להתקנה ראשונית מפעילים את Install-Bridge.ps1 מתוך תיקיית הפלט, או משתמשים בכפתור ההתקנה בממשק. להסרה מפעילים את Uninstall-Bridge.ps1.

## מבנה הפרויקט

- src/Diburit.Core — חוזים וטיפוסים בלתי תלויים ב־Windows.
- src/Diburit.Audio.Windows — גילוי התקני שמע ב־Windows.
- src/Diburit.Bluetooth.Windows — מצב שכבת Bluetooth.
- src/WindowsPhoneBridge/Upstream — רכיבי גשר/הקלטה המבוססים על המקור של YAHBDK.
- src/Diburit.App — ממשק WPF, חיבור לגשר והקלטת שיחה.
- tests/Diburit.Core.Tests — בדיקות יחידה.
- docs — ארכיטקטורה, מימוש HFP, תאימות Titanium ותוכנית בדיקות.

## מודם Titanium

הפרמטרים הציבוריים שנרשמו עד כה: 8,000 דגימות לשנייה, 40 Baud, FSK בתדרי 900/1700Hz, Reed–Solomon עם 20 סמלי תיקון, interleave step של 40, chirp סנכרון באורך 0.8 שניות ו־magic byte ASCII B (0x42). אלה אינם מפרט מסגרות מלא. אין לטעון לתאימות לפני בדיקה מול קוד המקור המקורי או קובצי WAV מורשים.

ראו docs/TITANIUM-COMPATIBILITY.md.

## תיעוד

- docs/ARCHITECTURE.md
- docs/HFP-HF-IMPLEMENTATION.md
- docs/TITANIUM-COMPATIBILITY.md
- docs/TEST-PLAN.md
- docs/DEVELOPMENT-MILESTONES.md
- CONTRIBUTING.md

## רישוי וייחוס

הגשר ורכיבי ההקלטה מבוססים על פרויקט דיבורית מאת **@YAHBDK**, תחת Apache License 2.0. נשמרו קובצי LICENSE ו־NOTICE המקוריים, ונוספו הערות לשינויים. אין להסיר את ייחוס היוצר המקורי. ראו third_party/YAHBDK/.

הקוד החדש שנכתב עבור IS-IVR אינו מחליף את הרישיון או תנאי הייחוס של רכיבי צד שלישי.