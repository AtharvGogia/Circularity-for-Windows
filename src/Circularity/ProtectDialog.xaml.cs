using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Circularity.Engine;

namespace Circularity;

/// <summary>Asks for a password (confirmed twice) to protect one or more PDFs or documents.</summary>
internal partial class ProtectDialog : Window
{
    private bool _syncing;

    /// <summary>The chosen password, once the dialog has returned true.</summary>
    public string? Password { get; private set; }

    public ProtectDialog(string[] files)
    {
        InitializeComponent();

        Heading.Text = files.Length == 1
            ? $"Protect {Path.GetFileName(files[0])}"
            : $"Protect {files.Length} files";

        bool hasNonPdf = files.Any(f => Formats.NormalizedExtension(f) != "pdf");
        if (hasNonPdf)
        {
            DocumentNote.Text = files.Length == 1
                ? "The result is saved as a new PDF. Your original file isn't changed or locked."
                : "Documents are saved as new PDFs. Your original files aren't changed or locked.";
            DocumentNote.Visibility = Visibility.Visible;
        }

        PasswordInput.PasswordChanged += (_, _) => OnPasswordChanged(fromVisible: false);
        PasswordVisibleInput.TextChanged += (_, _) => OnPasswordChanged(fromVisible: true);
        ConfirmInput.PasswordChanged += (_, _) => OnConfirmChanged(fromVisible: false);
        ConfirmVisibleInput.TextChanged += (_, _) => OnConfirmChanged(fromVisible: true);
        ShowPasswordCheck.Checked += (_, _) => ToggleVisibility(show: true);
        ShowPasswordCheck.Unchecked += (_, _) => ToggleVisibility(show: false);

        Loaded += (_, _) =>
        {
            WindowHelpers.ForceForeground(this);
            PasswordInput.Focus();
        };

        Update();
    }

    private string CurrentPassword => ShowPasswordCheck.IsChecked == true ? PasswordVisibleInput.Text : PasswordInput.Password;
    private string CurrentConfirm => ShowPasswordCheck.IsChecked == true ? ConfirmVisibleInput.Text : ConfirmInput.Password;

    private void OnPasswordChanged(bool fromVisible)
    {
        if (_syncing)
            return;
        _syncing = true;
        if (fromVisible)
            PasswordInput.Password = PasswordVisibleInput.Text;
        else
            PasswordVisibleInput.Text = PasswordInput.Password;
        _syncing = false;
        Update();
    }

    private void OnConfirmChanged(bool fromVisible)
    {
        if (_syncing)
            return;
        _syncing = true;
        if (fromVisible)
            ConfirmInput.Password = ConfirmVisibleInput.Text;
        else
            ConfirmVisibleInput.Text = ConfirmInput.Password;
        _syncing = false;
        Update();
    }

    private void ToggleVisibility(bool show)
    {
        bool focusPassword = PasswordInput.IsKeyboardFocused || PasswordVisibleInput.IsKeyboardFocused;
        bool focusConfirm = ConfirmInput.IsKeyboardFocused || ConfirmVisibleInput.IsKeyboardFocused;

        _syncing = true;
        if (show)
        {
            PasswordVisibleInput.Text = PasswordInput.Password;
            ConfirmVisibleInput.Text = ConfirmInput.Password;
        }
        else
        {
            PasswordInput.Password = PasswordVisibleInput.Text;
            ConfirmInput.Password = ConfirmVisibleInput.Text;
        }
        _syncing = false;

        PasswordInput.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PasswordVisibleInput.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ConfirmInput.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ConfirmVisibleInput.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        if (focusPassword)
        {
            if (show)
            {
                PasswordVisibleInput.Focus();
                PasswordVisibleInput.CaretIndex = PasswordVisibleInput.Text.Length;
            }
            else
            {
                PasswordInput.Focus();
            }
        }
        else if (focusConfirm)
        {
            if (show)
            {
                ConfirmVisibleInput.Focus();
                ConfirmVisibleInput.CaretIndex = ConfirmVisibleInput.Text.Length;
            }
            else
            {
                ConfirmInput.Focus();
            }
        }
        Update();
    }

    private void Update()
    {
        if (OkButton == null)
            return;

        string password = CurrentPassword;
        string confirm = CurrentConfirm;
        bool hasLineBreak = password.IndexOfAny(new[] { '\r', '\n' }) >= 0;
        bool tooLong = Encoding.UTF8.GetByteCount(password) > PdfProtectConverter.MaxPasswordUtf8Bytes;
        bool mismatch = confirm.Length > 0 && password != confirm;

        if (hasLineBreak)
        {
            ValidationText.Text = "Passwords can't contain line breaks.";
            ValidationText.Visibility = Visibility.Visible;
        }
        else if (tooLong)
        {
            ValidationText.Text = "That password is too long. Try a shorter one.";
            ValidationText.Visibility = Visibility.Visible;
        }
        else if (mismatch)
        {
            ValidationText.Text = "Passwords don't match.";
            ValidationText.Visibility = Visibility.Visible;
        }
        else
        {
            ValidationText.Text = "";
            ValidationText.Visibility = Visibility.Collapsed;
        }

        OkButton.IsEnabled = password.Length > 0 && password == confirm && !tooLong && !hasLineBreak;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string password = CurrentPassword;
        if (password.Length == 0
            || password != CurrentConfirm
            || Encoding.UTF8.GetByteCount(password) > PdfProtectConverter.MaxPasswordUtf8Bytes
            || password.IndexOfAny(new[] { '\r', '\n' }) >= 0)
        {
            return;
        }

        Password = password;
        DialogResult = true;
    }
}
