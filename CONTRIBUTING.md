# הנחיות למפתח

## לפני שינוי קוד

1. לקרוא את README ואת מסמכי ARCHITECTURE, HFP-HF-IMPLEMENTATION ו־TITANIUM-COMPATIBILITY.
2. לא להניח שמאגר זה מכיל את מימוש הדיבורית המקורי. המאגר נוצר מאפס.
3. לא להעתיק קוד ממאגר אחר לפני בדיקת רישיון ותיעוד מקור.
4. לא לסמן תכונה כפעילה לפני בדיקת חומרה.

## כללי מימוש

- להעדיף שינויים קטנים ומודולריים.
- להשאיר לוגיקה בלתי תלויה ב־Windows בתוך Diburit.Core.
- להשאיר API של Windows בתוך פרויקטי Windows.
- לא לבצע פעולות Bluetooth או Audio כבדות ב־UI thread.
- כל stream חייב לתמוך ב־CancellationToken ולשחרר משאבים ב־Dispose.
- callbacks של אודיו אינם רשאים לחסום, לבצע I/O לקבצים או להקצות זיכרון ללא גבול.
- כל buffer חייב להיות מוגבל בגודל.
- לא לשמור קובץ שהתקבל ישירות ליעד הסופי לפני אימות.
- להוסיף בדיקות יחידה לכל parser, state machine, codec ו־file operation.

## Pull Requests

כל PR צריך לכלול:
- תיאור הבעיה והפתרון.
- אילו שכבות השתנו.
- תוצאות build/test.
- בדיקות חומרה שבוצעו, או הצהרה מפורשת שלא בוצעו.
- לוגים/קבצי WAV לדוגמה ללא מידע אישי.
- מגבלות ידועות ותוכנית rollback אם השינוי כולל driver.

## פקודות מקומיות

```powershell
dotnet restore Diburit.sln
dotnet build Diburit.sln -c Release
dotnet test Diburit.sln -c Release
```