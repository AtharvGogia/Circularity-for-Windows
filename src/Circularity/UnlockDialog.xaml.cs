using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Circularity.Engine;

namespace Circularity;

/// <summary>Asks for the password to unlock one or more PDFs, checking it against the first file before closing.</summary>
internal partial class UnlockDialog : Window
{
    private readonly string _firstFile;
    private readonly Func<string, string, CancellationToken, Task<bool>> _checkPassword;
    private CancellationTokenSource? _checkCts;
    private bool _syncing;
    private bool _checking;

    /// <summary>The verified password, once the dialog has returned true.</summary>
    public string? Password { get; private set; }

    public UnlockDialog(string[] files, Func<string, string, CancellationToken, Task<bool>>? checkPassword = null)
    {
        InitializeComponent();
        _firstFile = files[0];
        _checkPassword = checkPassword ?? PdfProtectConverter.CheckPasswordAsync;

        Heading.Text = files.Length == 1
            ? $"Unlock {Path.GetFileName(files[0])}"
            : $"Unlock {files.Length} PDFs";
        SubHeading.Text = files.Length == 1
            ? "Enter the password to save an unlocked copy."
            : "Enter the password for these PDFs. One password is tried for all of them.";

        PasswordInput.PasswordChanged += (_, _) => OnPasswordChanged(fromVisible: false);
        PasswordVisibleInput.TextChanged += (_, _) => OnPasswordChanged(fromVisible: true);
        ShowPasswordCheck.Checked += (_, _) => ToggleVisibility(show: true);
        ShowPasswordCheck.Unchecked += (_, _) => ToggleVisibility(show: false);

        Loaded += (_, _) =>
        {
            WindowHelpers.ForceForeground(this);
            PasswordInput.Focus();
        };
        Closed += (_, _) =>
        {
            _checkCts?.Cancel();
            _checkCts?.Dispose();
        };

        Update();
    }

    private string CurrentPassword => ShowPasswordCheck.IsChecked == true ? PasswordVisibleInput.Text : PasswordInput.Password;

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
        ClearError();
        Update();
    }

    private void ToggleVisibility(bool show)
    {
        bool focused = PasswordInput.IsKeyboardFocused || PasswordVisibleInput.IsKeyboardFocused;
        _syncing = true;
        if (show)
            PasswordVisibleInput.Text = PasswordInput.Password;
        else
            PasswordInput.Password = PasswordVisibleInput.Text;
        _syncing = false;

        PasswordInput.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PasswordVisibleInput.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        if (focused)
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
        Update();
    }

    private void Update()
    {
        if (OkButton == null)
            return;
        OkButton.IsEnabled = !_checking && CurrentPassword.Length > 0;
    }

    private void ClearError()
    {
        ErrorText.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void SetChecking(bool checking)
    {
        _checking = checking;
        PasswordInput.IsEnabled = !checking;
        PasswordVisibleInput.IsEnabled = !checking;
        ShowPasswordCheck.IsEnabled = !checking;
        Update();
    }

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_checking)
            return;

        string password = CurrentPassword;
        if (password.Length == 0)
            return;

        ClearError();
        SetChecking(true);
        _checkCts?.Cancel();
        _checkCts?.Dispose();
        var cts = _checkCts = new CancellationTokenSource();

        try
        {
            bool ok = await _checkPassword(_firstFile, password, cts.Token);
            if (!IsLoaded)
                return;
            if (ok)
            {
                Password = password;
                DialogResult = true;
                return;
            }
            ShowError("That isn't the right password.");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!IsLoaded)
                return;
            ShowError(ex.Message);
        }
        finally
        {
            if (IsLoaded && DialogResult != true)
            {
                SetChecking(false);
                if (ShowPasswordCheck.IsChecked == true)
                {
                    PasswordVisibleInput.Focus();
                    PasswordVisibleInput.SelectAll();
                }
                else
                {
                    PasswordInput.Focus();
                    PasswordInput.SelectAll();
                }
            }
        }
    }
}
