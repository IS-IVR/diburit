# מימוש HFP ב־Windows — ממצאי המקור והחסם שנותר

## ממצא מרכזי מקוד המקור של YAHBDK

הפרויקט המקורי אינו מממש בעצמו RFCOMM/SCO או את תפקיד HFP Hands-Free. הוא משתמש בממשקי Windows:

- PhoneLineTransportDevice.GetDeviceSelector(PhoneLineTransport.Bluetooth) לאיתור התקני טלפון נתמכים.
- PhoneLineTransportDevice.FromId ליצירת התקן טלפון.
- RequestAccessAsync לבקשת גישה.
- RegisterApp לרישום האפליקציה כיישום שמנהל Phone Line Transport.
- ConnectAsync לחיבור לטלפון.
- PhoneCallManager.RequestStoreAsync ו־RequestLineWatcher לאיתור קווי טלפון.
- PhoneLine.DialWithResultAsync לחיוג.
- PhoneCall.AcceptIncomingAsync, EndAsync, HoldAsync, ResumeFromHoldAsync, MuteAsync, UnmuteAsync ו־SendDtmfKeyAsync לניהול שיחה.
- PhoneCall.ChangeAudioDeviceAsync(PhoneCallAudioDevice.LocalDevice) להעברת שמע השיחה למחשב, ו־RemoteDevice להחזרתו לטלפון.

המשמעות: Windows הוא שמחזיק את מימוש Bluetooth/HFP והעברת שמע השיחה. היישום מבקש מה־OS לנהל שיחה ולנתב את השמע. אין כאן מימוש תוכנתי פרטי של ערוץ SCO.

## רישום החבילה הוא תנאי חובה

הגשר מופעל כ־Windows AppX package עם Full Trust ויכולות:
- phoneCall
- phoneLineTransportManagement
- runFullTrust
- unvirtualizedResources
- Bluetooth
- microphone

ה־App Execution Alias של הפרויקט החדש הוא DiburitHfpBridge.exe. היישום מפעיל את הכינוי כדי ש־Windows יזהה את רכיב הגשר שרשום כחבילה.

רכיב החבילה נבנה ב־src/WindowsPhoneBridge/build.ps1 ונרשם למשתמש הנוכחי באמצעות Install-Bridge.ps1. אין צורך בהרשאות מנהל, אבל Windows Developer Mode ושירות AppX/Firewall פעיל נדרשים לרישום צדדי. הגשר המקורי מדווח במפורש על חסימת הרשאת phoneCall, כשל רישום, מכשיר לא זמין וניתוקי Bluetooth.

## מגבלת גרסת Windows

קוד המקור המקורי בודק CALLS_BUILD = 20348. לכן הגשר לא יפעל במערכות ישנות יותר. דרישת המוצר המוצהרת במקור היא Windows 11 x64.

## ניתוב שמע לעומת זרם PCM

ChangeAudioDeviceAsync(LocalDevice) מעביר את שמע השיחה להתקני התקשורת המקומיים של Windows. הוא אינו מספק לאפליקציה raw SCO/eSCO או זרם PCM ישיר.

הקלטת המקור Recorder.cs פותחת WASAPI capture על:
- התקן render בתפקיד Communications (שמע הצד המרוחק).
- התקן render ברירת מחדל נוסף אם הוא שונה.
- התקן capture בתפקיד Communications (המיקרופון המקומי).

היא ממירה ל־16 kHz mono PCM, מערבבת שמע רמקול ומיקרופון וכותבת WAV. זה נתיב הקלטה, לא API של מודם חי ולא נתיב הזרקת שמע למיקרופון.

## דרישות להשלמת מודם העברת קבצים

1. **קבלה:** לבודד וללכוד את התקן ה־communications render שבו מושמע הצד המרוחק, בלי לערבב את המיקרופון המקומי.
2. **שליחה:** להוכיח כיצד ניתן להזרים PCM אל uplink של שיחת הטלפון. השמעת WAV ברמקול רגיל אינה מוכיחה שהצליל מגיע למיקרופון של הטלפון.
3. למדוד sample rate, channels, drift, latency, underrun/overrun והפרעות של מערכת השמע.
4. לבטל או לשלוט ב־AGC, noise suppression, echo cancellation וכל עיבוד אחר שעלול לשנות את אות המודם.
5. לחבר encoder/decoder רק אחרי שיש נתיב שמע אמין בשני הכיוונים.

## קריטריון קבלה

- הטלפון מופיע ב־Windows כ־PhoneLineTransport Bluetooth device.
- AppX registration וה־PhoneCall access מצליחים.
- חיבור/ניתוק וחיוג/מענה/ניתוק נבדקו מול טלפון אמיתי.
- שמע דו־כיווני עובר בזמן שיחה.
- לכידה נפרדת של downlink נמדדת ומאומתת.
- שליחת אות בדיקה אל uplink מאומתת בהקלטה בצד המרוחק.
- רק לאחר מכן ניתן לסמן את שכבת התקשורת למודם כזמינה.

## אחריות מקור ורישוי

מימוש גשר השיחות מבוסס על YAHBDK Diburit 1.18.0.0. שמות הקבצים, הייחוס, LICENSE ו־NOTICE נשמרים ב־third_party/YAHBDK/.