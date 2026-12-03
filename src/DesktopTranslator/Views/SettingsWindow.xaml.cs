using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;

namespace DesktopTranslator;

public partial class SettingsWindow : Window
{
    internal SettingsWindow(bool hasKey, string? problem)
    {
        InitializeComponent();
        Status.Text = hasKey ? "已保存密钥。输入新密钥可更新。" : problem;
        Loaded += (_, _) => KeyInput.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        string key = KeyInput.Password.Trim();
        if (!CredentialStore.IsValidKey(key))
        {
            SetStatus("请输入有效的DeepSeek API Key。", isError: true);
            return;
        }

        try
        {
            CredentialStore.Save(key);
            KeyInput.Clear();
            SetStatus("密钥已保存。可在其他应用按Alt+T。");
        }
        catch (Win32Exception)
        {
            SetStatus("无法保存密钥，请检查Windows凭据管理器。", isError: true);
        }
    }

    private void SetStatus(string message, bool isError = false)
    {
        Status.Text = message;
        Status.Foreground = (Brush)FindResource(isError ? "ErrorInk" : "MutedInk");
        UIElementAutomationPeer.FromElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
