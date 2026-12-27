# דיבורית — ניהול שיחות והעברת קבצים בקול

יישום Windows בעברית שמחבר טלפון Bluetooth למחשב, מאפשר ניהול שיחות מהמחשב, ומיועד להעברת קבצים דרך שמע השיחה.

הפרויקט נוצר במאגר GitHub עצמאי. שכבת שיחות Windows מבוססת על רכיב HFP של פרויקט **דיבורית** המקורי מאת **@YAHBDK**, ברישיון Apache 2.0, תוך שמירת הקרדיט והרישיון. פרטי המקור והשינויים נמצאים ב־third_party/YAHBDK/UPSTREAM.md.

## מה כבר נמצא במאגר

- ממשק WPF עברי RTL.
- איתור טלפונים מצומדים באמצעות Windows PhoneLineTransport APIs.
- רישום רכיב AppX עם יכולות Windows הנדרשות לטיפול בשיחות.
- חיבור וניתוק מהטלפון, חיוג, מענה וסיום שיחה.
- קבלת אירועי מצב מהטלפון, מעקב חיבור מחדש וניתוב שמע דרך Windows.
- הקלטת שיחה לקובץ WAV בעזרת רכיב ההקלטה המקורי.
- כלי PBAP/OBEX לקריאת אנשי קשר ויומן שיחות דרך Bluetooth (שכבת הגשר קיימת; ממשק אנשי קשר עדיין בפיתוח).
- מנוע פרוטוקול עצמאי להעברת קבצים: חלוקה למנות, מסגרות עם CRC-32, קבלת מנות שלא לפי הסדר, זיהוי כפילויות, איחוד ואימות SHA-256, ACK ומעקב אחר שידורים חוזרים.
- מקודד ומפענח אצווה לשני סוגי אותות: Binary FSK ב־40 baud ו־4-FSK ב־50 baud, שניהם ל־PCM מונו 8kHz.
- שמירת קובץ שהתקבל בעזרת קובץ זמני, אימות SHA-256 והעברה ליעד ללא דריסה כברירת מחדל.
- שכבת WASAPI ראשונית להשמעת PCM להתקן Render שנבחר ולכידת Loopback מהתקן Render מקומי שנבחר, באמצעות NAudio שכבר משולב בפרויקט.
- בדיקה של מיקרופון ברירת המחדל לתקשורת, ללא שינוי אוטומטי של הגדרות הקול.
- בדיקות יחידה למנתח הודעות HFP, framing של RFCOMM, מנוע העברת הקבצים, מודמי השמע ושמירת קבצים.
- GitHub Actions לבנייה ובדיקות ב־Windows.

## מצב העברת קבצים

**נוספו שכבת הפרוטוקול, מקודדי/מפענחי שמע אצוות, שמירה בטוחה ושכבת WASAPI ראשונית. עדיין אין העברת קבצים דרך שיחת טלפון מתוך הממשק.** הפרוטוקול החדש אינו תואם Titanium או STREAMER V3 ואינו משתמש בקוד שהועלה בפורום. הוא נכתב עצמאית.

עדיין חסרים:
- התקן מיקרופון וירטואלי. הפרויקט אינו מתקין דרייבר kernel ואינו כולל קובצי SYS/INF.
- הוכחה ש־Windows Calls/HFP משתמש במיקרופון הווירטואלי כמיקרופון uplink בשיחה.
- מפענח PCM רציף בזמן אמת ותיקון תזמון/סטיית תדר.
- חיבור שכבת ה־ACK למנוע שידור חי ולזמני timeout אמיתיים.
- התאמת קצב השידור וגודל המנות למדידות בערוץ שיחה. 4-FSK מספק קצב גולמי תאורטי של 100bit/s בלבד, לפני תקורה, תיקון שגיאות ו־ACK.
- בדיקות התאמה לערוץ טלפון אמיתי, כולל echo, שינויי gain, clipping ורעש.

כפתור ההעברה יישאר מושבת עד להשלמת חיבור PCM דו־כיווני וביצוע בדיקות חומרה.

## תכנון הפרוטוקול

- Manifest עם מזהה העברה, שם קובץ, אורך, גודל מנה, מספר מנות ו־SHA-256.
- מסגרות עם Magic, גרסת פרוטוקול, סוג, מזהה, מספר רצף, אורך מטען ו־CRC-32.
- מנות נתונים בגודל ברירת מחדל של 256 בתים (עד 1024).
- ACK נפרד לכל מנה, ACK למניפסט והודעת Complete לאחר אימות הקובץ.
- מקלט התומך בקבלת מנות שלא לפי הסדר ובמניעת ספירה כפולה של מנות חוזרות.
- מגבלת קובץ ברירת מחדל 64 MiB.

ראו [תיאור הפרוטוקול](docs/FILE-TRANSFER-PROTOCOL.md), [מודם השמע](docs/PHONE-AUDIO-MODEM.md), [תכנון חיבור PCM](docs/PCM-INTEGRATION-PLAN.md) ו[מחקר המיקרופון הווירטואלי](docs/VIRTUAL-MICROPHONE-RESEARCH.md).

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

- src/Diburit.Core — חוזים, מכונת מצבים, פרוטוקול העברת קבצים ומודמי שמע בלתי תלויים ב־Windows.
- src/Diburit.Audio.Windows — גילוי התקני שמע וזרמי WASAPI.
- src/Diburit.Bluetooth.Windows — מצב שכבת Bluetooth.
- src/WindowsPhoneBridge/Upstream — רכיבי גשר/הקלטה המבוססים על המקור של YAHBDK.
- src/Diburit.App — ממשק WPF, חיבור לגשר והקלטת שיחה.
- tests/Diburit.Core.Tests — בדיקות יחידה.
- docs — ארכיטקטורה, מימוש HFP, תאימות Titanium ותוכנית בדיקות.

## מודם Titanium

הפרמטרים הציבוריים שנרשמו עד כה: 8,000 דגימות לשנייה, 40 Baud, FSK בתדרי 900/1700Hz, Reed–Solomon עם 20 סמלי תיקון, interleave step של 40, chirp סנכרון באורך 0.8 שניות ו־magic byte ASCII B (0x42). אלה אינם מפרט מסגרות מלא. מנוע ההעברה החדש אינו מימוש Titanium.

ראו docs/TITANIUM-COMPATIBILITY.md.

## תיעוד

- docs/ARCHITECTURE.md
- docs/HFP-HF-IMPLEMENTATION.md
- docs/TITANIUM-COMPATIBILITY.md
- docs/FILE-TRANSFER-PROTOCOL.md
- docs/PHONE-AUDIO-MODEM.md
- docs/PCM-INTEGRATION-PLAN.md
- docs/VIRTUAL-MICROPHONE-RESEARCH.md
- docs/TRANSFER-IMPLEMENTATION-STATUS.md
- docs/TEST-PLAN.md
- docs/DEVELOPMENT-MILESTONES.md
- CONTRIBUTING.md

## רישוי וייחוס

הגשר ורכיבי ההקלטה מבוססים על פרויקט דיבורית מאת **@YAHBDK**, תחת Apache License 2.0. נשמרו קובצי LICENSE ו־NOTICE המקוריים, ונוספו הערות לשינויים. אין להסיר את ייחוס היוצר המקורי. ראו third_party/YAHBDK/.

הקוד החדש שנכתב עבור IS-IVR אינו מחליף את הרישיון או תנאי הייחוס של רכיבי צד שלישי.
