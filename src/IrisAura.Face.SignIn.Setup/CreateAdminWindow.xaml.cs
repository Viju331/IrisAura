using System.Windows;

namespace IrisAura.Face.SignIn.Setup;

/// <summary>Creates the recovery administrator account (name + password typed twice; the password is never stored).</summary>
public partial class CreateAdminWindow : Window
{
    public CreateAdminWindow() => InitializeComponent();

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length is 0 or > 20 || name.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')))
        {
            Message.Text = "Use letters, digits, _ . - only (up to 20 characters).";
            return;
        }

        if (PasswordBox.Password.Length < 6)
        {
            Message.Text = "Use a password of at least 6 characters.";
            return;
        }

        if (PasswordBox.Password != AgainBox.Password)
        {
            Message.Text = "The two passwords are not the same.";
            return;
        }

        var error = RecoveryChecks.CreateAdministrator(name, PasswordBox.Password);
        PasswordBox.Clear();
        AgainBox.Clear();
        if (error is not null)
        {
            Message.Text = error;
            return;
        }

        MessageBox.Show(this, $"Administrator account '{name}' created. Keep its name and password safe; it appears on the sign-in screen under Other user.", "IrisAura face sign-in");
        DialogResult = true;
    }
}
