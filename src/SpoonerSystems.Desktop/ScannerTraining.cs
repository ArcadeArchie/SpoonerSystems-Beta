using Avalonia.Media.Imaging;
using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop;

public sealed partial class MiningView
{
    private Bitmap? crop;
    private void AttachTraining()
    {
        MiningScanner Stored()
        {
            if (scanner != null) return scanner;
            var reader = new MiningScanner(_ => {});
            if (owner.DataFile("scanner-learned.txt") is { } path) reader.LoadLessons(path);
            return reader;
        }
        void Report(MiningScanner reader) => Lessons.Text = $"{reader.LessonCount} {Appearance.Translate("saved samples")} · {Appearance.Translate("digits")} {reader.DigitsKnown}";
        var settings = Stored();
        Report(settings);
        AskLesson.IsChecked = settings.Asks;
        AskLesson.IsCheckedChanged += (_,_) =>
        {
            var reader = Stored();
            reader.SetAsks(AskLesson.IsChecked == true);
            if (!reader.Asks) { reader.Skip(); CloseLesson(); }
        };
        long until = 0;
        ForgetLessons.Click += (_,_) =>
        {
            if (until < Environment.TickCount64)
            {
                until = Environment.TickCount64 + 5000;
                ForgetLessons.Content = Appearance.Translate("Confirm reset");
                return;
            }
            var reader = Stored();
            reader.ForgetLessons(); Report(reader);
            until = 0;
            ForgetLessons.Content = Appearance.Translate("Reset training…");
        };
        SkipLesson.Click += (_,_) => { scanner?.Skip(); CloseLesson(); };
        Teach.Click += (_,_) =>
        {
            if (scanner == null || !int.TryParse(TeachValue.Text,out int value) || value is < 1000 or >= 1000000)
            { TeachState.Text = Appearance.Translate("Enter four to six digits."); return; }
            if (!scanner.IsSignature(value) && Unlisted.IsChecked != true)
            { TeachState.Text = Appearance.Translate("This value is outside the known signatures. Check the digits and confirm."); return; }
            var learned = scanner.Teach(value,Unlisted.IsChecked==true);
            Rs.Text = value.ToString();
            Report(scanner);
            if (!learned) Lessons.Text += Appearance.Translate(" · used once, unclear shapes");
            CloseLesson();
        };
    }

    private void ShowLesson(MiningScanner.Tag tag)
    {
        if (tag.Jpg==null || AskLesson.IsChecked != true) return;
        CloseLesson();
        using var buffer = new MemoryStream(tag.Jpg);
        TagPreview.Source = crop = new Bitmap(buffer);
        TeachValue.Text = tag.Guess > 0 ? tag.Guess.ToString() : "";
        TeachState.Text = Appearance.Translate("Check the digits before saving. Only the learned shapes and pin properties are kept locally.");
        Unlisted.IsChecked = false;
        TeachPanel.IsVisible = true;
    }

    private void CloseLesson()
    {
        TeachPanel.IsVisible = false;
        TagPreview.Source = null;
        crop?.Dispose();
        crop = null;
    }
}
