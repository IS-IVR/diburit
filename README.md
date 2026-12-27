# דיבורית — HFP + העברת קבצים בקול

פרויקט Windows עצמאי שמטרתו לשלב:
1. חיבור טלפון כשר למחשב בתפקיד Bluetooth Hands-Free Unit (HF).
2. שליטה בשיחה מהמחשב.
3. העברת קבצים על גבי ערוץ השמע של השיחה, ללא תלות בחיבור אינטרנט במחשב המקבל.

> **מצב נוכחי:** מאגר חדש. זהו בסיס הנדסי ראשוני, לא מוצר עובד ולא מימוש מלא של HFP. בפרט, עדיין לא קיים כאן רכיב שמציג את Windows כהתקן HFP Hands-Free לטלפון. לא נציג חיוג או העברת קבצים כפעילים עד שקיים מימוש כזה ונבדק מול טלפון אמיתי.

## עקרון התכנון

הטלפון הוא Audio Gateway (AG); המחשב צריך לפעול כ־Hands-Free Unit (HF). שכבת HFP אחראית לזיהוי, הקמת ערוץ הבקרה RFCOMM, משא ומתן על יכולות, פקודות AT וחיבור שמע SCO/eSCO. רק לאחר שהשכבה הזאת קיימת אפשר להעביר את שמע השיחה למודם הנתונים.

שכבות הפרויקט מופרדות:
- **HFP / Bluetooth:** תפקיד HF, חיבור, פקודות AT ומצב שיחה.
- **Audio:** זרם PCM דו־כיווני עם בחירת התקנים, תזמון וניטור.
- **Transfer:** פרופיל מודם אקוסטי, קידוד/פענוח, בדיקת תקינות ושמירת קובץ.
- **UI:** ממשק עברי שמציג בבירור מה מחובר ומה עדיין לא זמין.

## מודם הנתונים

הדיון הציבורי של פרויקט Titanium מתאר פרופיל ניסיוני עם 8,000 דגימות לשנייה, 40 Baud, FSK בתדרי 900/1700Hz, תיקון Reed–Solomon של 20 סמלים, Interleaving במדרגה 40, אות סנכרון Chirp באורך 0.8 שניות ובית קסם \`B\`. אלה פרמטרים שפורסמו, אך אין להסיק מהם לבדם את כל פורמט המסגרות. לכן לא נכריז על תאימות מלאה עד שמימוש עצמאי ייבדק מול קובצי WAV מקוריים ומקרי בדיקה.

## דרישות פיתוח

- Windows 10/11 x64; הבדיקות הראשונות יתבצעו ב־Windows 11.
- .NET 10 LTS.
- Visual Studio 2026 או .NET 10 SDK.
- Bluetooth Classic adapter שתומך ב־HFP וב־SCO/eSCO, ובטלפון שמאפשר חיבור HFP.

## בנייה

\`\`\`powershell
dotnet restore Diburit.sln
dotnet build Diburit.sln -c Release
dotnet test Diburit.sln -c Release
\`\`\`

## סטטוס

| רכיב | מצב |
|---|---|
| שלד פתרון וממשק עברי | בבנייה |
| ניתוח פקודות AT ומכונת מצבים | בסיס ראשוני |
| זיהוי התקני שמע של Windows | בסיס ראשוני |
| Windows בתפקיד HFP Hands-Free | חסר — חסם מרכזי |
| זרם SCO/eSCO דו־כיווני | חסר — תלוי בפתרון HFP |
| Titanium encoder/decoder תואם | חסר — דורש מפרט מסגרות ובדיקות תאימות |
| בדיקות חומרה מול טלפון | טרם בוצעו |

## תיעוד הנדסי

- [ארכיטקטורה](docs/ARCHITECTURE.md)
- [חסם HFP ותכנון תפקיד HF](docs/HFP-HF-IMPLEMENTATION.md)
- [פרופיל מודם ודרישות תאימות](docs/TITANIUM-COMPATIBILITY.md)
- [תוכנית בדיקות](docs/TEST-PLAN.md)
- [הנחיות למפתח שממשיך את העבודה](CONTRIBUTING.md)

## מקורות טכניים

- [Microsoft: Bluetooth Classic Audio — HFP/A2DP endpoints](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-classic-audio)
- [Microsoft: Bluetooth HFP device startup](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/startup)
- [Microsoft: Bluetooth HFP bypass audio streaming](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/bluetooth-hfp-bypass-audio-streaming)
- [דיון פרוטוקול Titanium והקוד שפורסם בו](https://mitmachim.top/topic/92298)

## רישוי

טרם נבחר רישיון למאגר. אין להעתיק קוד מפרויקט צד שלישי עד שבודקים את הרישיון שלו ואת תנאי השימוש בו.