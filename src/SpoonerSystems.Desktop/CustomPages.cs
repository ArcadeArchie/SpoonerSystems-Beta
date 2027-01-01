using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SpoonerSystems.Desktop;

public sealed partial class MainWindow
{
    private string customPage = "Custom";
    private bool updatingPages, creatingPage, deletingPage;

    private static string PageLabel(string page) => DashboardLayout.Named(page) ? page[7..] : page;

    private IEnumerable<string> NamedPages() => profilesByShape.Keys.Select(DashboardLayout.Page)
        .Where(DashboardLayout.Named).Distinct().OrderBy(PageLabel, StringComparer.OrdinalIgnoreCase);

    private void UpdatePagePicker(string page)
    {
        updatingPages = true;
        customPage = page;
        string[] names = ["Custom", .. NamedPages().Select(PageLabel)];
        PagePicker.ItemsSource = names;
        PagePicker.SelectedIndex = Array.IndexOf(names, PageLabel(page));
        ManagePage.IsVisible = DashboardLayout.Named(page);
        updatingPages = false;
    }

    private void ChoosePage(object? sender, SelectionChangedEventArgs e)
    {
        if (updatingPages || PagePicker.SelectedItem is not string name) return;
        customPage = PagePicker.SelectedIndex == 0 ? "Custom" : "Custom/" + name;
        ManagePage.IsVisible = DashboardLayout.Named(customPage);
        LoadBoard();
    }

    private void CreatePage(object? sender, RoutedEventArgs e) => OpenPageTools(true);
    private void EditPage(object? sender, RoutedEventArgs e) => OpenPageTools(false);

    private void OpenPageTools(bool create)
    {
        creatingPage = create;
        deletingPage = false;
        CustomTitle.IsVisible = EditLayout.IsEnabled = false;
        PageTools.IsVisible = PageName.IsVisible = true;
        PageName.Text = create ? "" : PageLabel(customPage);
        ApplyPage.Content = create ? Appearance.Translate("Create") : Appearance.Translate("Rename");
        DeletePage.IsVisible = !create;
        PageName.Focus();
        PageName.SelectAll();
    }

    private void ClosePageTools(object? sender, RoutedEventArgs e)
    {
        PageTools.IsVisible = PageError.IsVisible = false;
        CustomTitle.IsVisible = CustomPage.IsSelected;
        EditLayout.IsEnabled = true;
    }

    private void ConfirmDelete(object? sender, RoutedEventArgs e)
    {
        deletingPage = true;
        PageName.IsVisible = DeletePage.IsVisible = false;
        ApplyPage.Content = Appearance.Translate("Delete page");
        PageMessage($"Delete all layouts for {PageLabel(customPage)}?");
    }

    private void PageMessage(string message)
    {
        PageError.Text = message;
        PageError.IsVisible = true;
    }

    private void SavePage(object? sender, RoutedEventArgs e)
    {
        string page = deletingPage ? "Custom" : "Custom/" + PageName.Text?.Trim();
        if (!deletingPage && (!DashboardLayout.Named(page) ||
            PageLabel(page).Equals("Custom", StringComparison.OrdinalIgnoreCase) ||
            NamedPages().Any(n => (creatingPage || n != customPage) && n.Equals(page, StringComparison.OrdinalIgnoreCase))))
        {
            PageMessage("Choose a unique page name.");
            return;
        }
        var saved = new Dictionary<string, BoardLayout>(profilesByShape);
        if (creatingPage)
        {
            var key = page + "." + DashboardLayout.ShapeOf(layoutKey);
            saved[key] = new(DashboardLayout.Default(key));
        }
        else
        {
            foreach (var (key, value) in profilesByShape.Where(x => DashboardLayout.Page(x.Key) == customPage))
            {
                saved.Remove(key);
                if (!deletingPage) saved[page + "." + DashboardLayout.ShapeOf(key)] = value;
            }
        }
        try
        {
            if (LayoutPath is string path) WindowSettings.SaveJson(path, saved);
            profilesByShape = saved;
            UpdatePagePicker(page);
            ClosePageTools(sender, e);
            LoadBoard(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { PageMessage("Unable to save. Check the data folder permissions."); }
    }
}
