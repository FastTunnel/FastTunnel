using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FastTunnel.Desktop;

public sealed partial class MainWindow
{
    private Button? activePeerAction;

    private void Navigate(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page })
            ShowPage(page);
    }

    private void ShowPage(string page)
    {
        PeersPage.IsVisible = page == "peers";
        TunnelsPage.IsVisible = page == "tunnels";
        SettingsPage.IsVisible = page == "settings";
        PeersNav.Classes.Set("selected", PeersPage.IsVisible);
        TunnelsNav.Classes.Set("selected", TunnelsPage.IsVisible);
        SettingsNav.Classes.Set("selected", SettingsPage.IsVisible);
    }

    private void OpenNewTunnel(object? sender, RoutedEventArgs e)
    {
        ShowPage("tunnels");
        AddTunnel(sender, e);
    }

    private void NavigateSettings(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section })
            ShowSettings(section);
    }

    private void ShowSettings(string section)
    {
        GeneralSettingsPage.IsVisible = section == "general";
        NodeSettingsPage.IsVisible = section == "node";
        ManualSettingsPage.IsVisible = section == "manual";
        AboutSettingsPage.IsVisible = section == "about";
        GeneralSettingsNav.Classes.Set("selected", GeneralSettingsPage.IsVisible);
        NodeSettingsNav.Classes.Set("selected", NodeSettingsPage.IsVisible);
        ManualSettingsNav.Classes.Set("selected", ManualSettingsPage.IsVisible);
        AboutSettingsNav.Classes.Set("selected", AboutSettingsPage.IsVisible);
    }

    private void OpenAvatarSettings(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section })
            return;

        AccountAvatarButton.Flyout?.Hide();
        ShowPage("settings");
        ShowSettings(section);
        (section == "about" ? AboutSettingsNav : GeneralSettingsNav).Focus();
    }

    private void OpenAvatarLink(object? sender, RoutedEventArgs e)
    {
        var url = (sender as Button)?.Tag switch
        {
            "account" => $"{ApiOrigin}/account",
            "help" => "https://github.com/FastTunnel/FastTunnel/blob/v3/README_zh.md",
            _ => null,
        };
        if (url is null)
            return;

        var launched = TryOpenBrowserPage(url);
        AvatarLinkError.IsVisible = !launched;
        if (launched)
            AccountAvatarButton.Flyout?.Hide();
    }

    private void OpenRepositoryLink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url })
            RepositoryLinkError.IsVisible = !TryOpenBrowserPage(url);
    }

    private static bool TryOpenBrowserPage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) &&
        address.Scheme is "https" or "http" && address.UserInfo.Length == 0 &&
        HandoffToBrowser(address.AbsoluteUri) == BrowserHandoff.Started;

    private void NavigatePeerWorkspace(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string section } action)
            return;

        ShowPeerSection(section, action);
    }

    private void ShowPeerSection(string section, Button? action)
    {
        PeerOverviewPane.IsVisible = section == "overview";
        PeerSharePane.IsVisible = section == "share";
        PeerConnectPane.IsVisible = section == "connect";
        PeerMeshPane.IsVisible = section == "mesh";
        PeerShareAction.Classes.Set("selected", PeerSharePane.IsVisible);
        PeerConnectAction.Classes.Set("selected", PeerConnectPane.IsVisible);
        PeerMeshAction.Classes.Set("selected", PeerMeshPane.IsVisible);

        if (PeerOverviewPane.IsVisible)
        {
            if (PeerOverviewAction.IsFocused)
                activePeerAction?.Focus();
            activePeerAction = null;
        }
        else
        {
            activePeerAction = action;
        }
        PeerOverviewAction.IsVisible = !PeerOverviewPane.IsVisible;
    }

    private static StackPanel Field(string name, Control control) =>
        Field(new TextBlock { Text = name }, control);

    private static StackPanel Field(TextBlock label, Control control)
    {
        label.Classes.Add("label");
        return new StackPanel { Spacing = 4, Children = { label, control } };
    }
}
