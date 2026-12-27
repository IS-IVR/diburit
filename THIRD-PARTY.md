# רכיבי צד שלישי וייחוס

## קוד מקור משולב

| רכיב | מקור | רישיון | מיקום |
|---|---|---|---|
| Windows HFP/PhoneLine bridge | YAHBDK Diburit 1.18.0.0 | Apache 2.0 | src/WindowsPhoneBridge/Upstream |
| PBAP/OBEX helper | YAHBDK Diburit 1.18.0.0 | Apache 2.0 | src/WindowsPhoneBridge/Upstream/Obex.cs |
| Sound meter | YAHBDK Diburit 1.18.0.0 | Apache 2.0 | src/WindowsPhoneBridge/Upstream/SoundMeter.cs |
| Windows call recorder and Voice helper | YAHBDK Diburit 1.18.0.0 | Apache 2.0 | src/WindowsPhoneBridge/Upstream/Recorder.cs, Voice.cs |

הקבצים המקוריים LICENSE ו־NOTICE נשמרים ב־third_party/YAHBDK/. קבצים ששונו מסומנים בהערת מקור בראש הקובץ. כל הפצה חייבת לשמר את הקרדיט ל־@YAHBDK ולציין את השינויים.

## חבילות NuGet

| חבילה | גרסה | שימוש |
|---|---:|---|
| NAudio | 3.4.0 | גילוי התקני Windows Audio |
| Microsoft.NET.Test.Sdk | 17.14.1 | תשתית בדיקות |
| xUnit | 2.9.3 | בדיקות יחידה |
| xunit.runner.visualstudio | 3.1.5 | הפעלת xUnit ב־Test SDK |

יש לעיין בקובצי הרישיון וההודעות של החבילות עצמן לפני הפצה בינארית. אין לשלב ספריות נוספות בלי להוסיף אותן לטבלה זו.