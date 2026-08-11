using System.Windows;
using System.Windows.Input;
using DesignerLockdown.Common;

namespace DesignerLockdown.OwnerPanel;

/// <summary>
/// Gates the Owner Console. First run: set a password (entered twice). Afterwards: verify it.
/// On a successful "set", the caller persists the new hash into the config.
/// </summary>
public partial class PasswordWindow : Window
{
    private readonly PolicyConfig _cfg;
    private readonly bool _setMode;

    /// <summary>True when this was the first-run "set password" flow, so the caller should persist.</summary>
    public bool WasSet => _setMode;

    public PasswordWindow(PolicyConfig cfg)
    {
        _cfg = cfg;
        _setMode = !cfg.OwnerAccess.IsSet;
        InitializeComponent();

        if (_setMode)
        {
            TitleText.Text = "Set owner password";
            SubText.Text = "First run: choose a password for this console. The designer will need it to open it.";
            Pw2.Visibility = Visibility.Visible;
            OkButton.Content = "Set password";
        }
        Loaded += (_, _) => Pw1.Focus();
    }

    private void Pw_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Submit();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Submit();
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }

    private void Submit()
    {
        if (_setMode)
        {
            string a = Pw1.Password, b = Pw2.Password;
            if (a.Length < 4) { Error("Choose a password of at least 4 characters."); return; }
            if (a != b) { Error("The two passwords don't match."); return; }
            var (hash, salt, iters) = PasswordHasher.HashPassword(a);
            _cfg.OwnerAccess.PasswordHash = hash;
            _cfg.OwnerAccess.Salt = salt;
            _cfg.OwnerAccess.Iterations = iters;
            DialogResult = true;   // caller will persist the config
            Close();
        }
        else
        {
            bool ok = PasswordHasher.VerifyPassword(
                _cfg.OwnerAccess.PasswordHash, _cfg.OwnerAccess.Salt, _cfg.OwnerAccess.Iterations, Pw1.Password);
            if (!ok) { Error("Wrong password."); Pw1.Clear(); Pw1.Focus(); return; }
            DialogResult = true;
            Close();
        }
    }

    private void Error(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
