using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Circularity.Engine;

namespace Circularity;

// The Extras section of Settings → Features (optional LibreOffice and Tesseract integrations).
internal partial class SettingsWindow
{
    private bool? _libreOfficeWasFound;
    private bool? _tesseractWasFound;

    // --- LibreOffice ---

    /// <summary>Checks whether LibreOffice is connected and updates the Extras section accordingly.</summary>
    private void RefreshLibreOffice(bool bypassCache = false)
    {
        var install = LibreOffice.Find(_settings.LibreOfficePath, bypassCache);
        ShowLibreOfficeState(install);

        bool found = install != null;
        if (_libreOfficeWasFound != found)
        {
            bool changed = _libreOfficeWasFound.HasValue;
            _libreOfficeWasFound = found;
            if (changed)
            {
                _diagnostics = null;
                if (!_loading)
                    RefreshButtons();
            }
        }
    }

    /// <summary>Applies a LibreOffice installation state to the Extras UI (also used by UI previews).</summary>
    internal void ShowLibreOfficeState(LibreOfficeInstallation? install)
    {
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            if (install != null)
            {
                LibreOfficeFoundPanel.Visibility = Visibility.Visible;
                LibreOfficeMissingPanel.Visibility = Visibility.Collapsed;
                UseLibreOfficeCheck.IsChecked = _settings.UseLibreOffice;
                string name = install.Version != null ? $"LibreOffice {install.Version}" : "LibreOffice";
                LibreOfficeStatusText.Text = $"Connected: {name}. Microsoft Office still comes first for formats it already handles.";
                LibreOfficeStatusText.ToolTip = install.ExePath;
                ClearLibreOfficePathButton.Visibility = !string.IsNullOrWhiteSpace(_settings.LibreOfficePath)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            else
            {
                LibreOfficeFoundPanel.Visibility = Visibility.Collapsed;
                LibreOfficeMissingPanel.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void UseLibreOffice_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        _settings.UseLibreOffice = UseLibreOfficeCheck.IsChecked == true;
        _diagnostics = null;
        Publish();
        RefreshButtons();
    }

    private void GetLibreOffice_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(LibreOffice.DownloadPage) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Log.Write($"Couldn't open the LibreOffice download page: {ex.Message}");
            MessageBox.Show(this, $"Couldn't open your browser. Visit {LibreOffice.DownloadPage} to download LibreOffice.", "Circularity");
        }
    }

    private void LocateLibreOffice_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Locate LibreOffice (soffice.exe)",
            Filter = "LibreOffice (soffice.exe)|soffice.exe",
            CheckFileExists = true,
        };
        if (_settings.LibreOfficePath != null
            && Path.GetDirectoryName(_settings.LibreOfficePath) is { } dir
            && Directory.Exists(dir))
        {
            dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) != true)
            return;

        if (!LibreOffice.IsValidChosenPath(dialog.FileName))
        {
            MessageBox.Show(this, "Pick soffice.exe from LibreOffice's program folder.", "Circularity");
            return;
        }

        _settings.LibreOfficePath = dialog.FileName;
        _settings.UseLibreOffice = true;
        LibreOffice.InvalidateCache();
        _diagnostics = null;
        Publish();
        RefreshLibreOffice(bypassCache: true);
        RefreshButtons();
    }

    private void ClearLibreOfficePath_Click(object sender, RoutedEventArgs e)
    {
        _settings.LibreOfficePath = null;
        LibreOffice.InvalidateCache();
        _diagnostics = null;
        Publish();
        RefreshLibreOffice(bypassCache: true);
        RefreshButtons();
    }

    // --- Text recognition (Tesseract) ---

    /// <summary>Checks whether Tesseract is connected and refreshes its language checkboxes.</summary>
    private void RefreshTesseract(bool bypassCache = false)
    {
        var install = Tesseract.Find(_settings.TesseractPath, bypassCache);
        var languages = install != null ? Tesseract.ListLanguages(install.ExePath, bypassCache) : TesseractLanguages.Empty;
        ShowTesseractState(install, languages);

        bool found = install != null && languages.Codes.Count > 0;
        if (_tesseractWasFound != found)
        {
            bool changed = _tesseractWasFound.HasValue;
            _tesseractWasFound = found;
            if (changed)
            {
                _diagnostics = null;
                if (!_loading)
                    RefreshButtons();
            }
        }
    }

    /// <summary>Applies a Tesseract installation and language list to the Extras UI (also used by UI previews).</summary>
    internal void ShowTesseractState(TesseractInstallation? install, TesseractLanguages? languages)
    {
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            if (install != null)
            {
                var installed = languages?.Codes ?? Array.Empty<string>();

                TesseractFoundPanel.Visibility = Visibility.Visible;
                TesseractMissingPanel.Visibility = Visibility.Collapsed;
                UseTextRecognitionCheck.IsChecked = _settings.UseTextRecognition;
                string name = install.Version != null ? $"Tesseract {install.Version}" : "Tesseract";
                TesseractStatusText.Text = $"Connected: {name}.";
                TesseractStatusText.ToolTip = install.ExePath;
                ClearTesseractPathButton.Visibility = !string.IsNullOrWhiteSpace(_settings.TesseractPath)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                BuildTesseractLanguages(installed);
            }
            else
            {
                TesseractFoundPanel.Visibility = Visibility.Collapsed;
                TesseractMissingPanel.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void BuildTesseractLanguages(IReadOnlyList<string> installed)
    {
        TesseractLanguagesPanel.Children.Clear();
        TesseractLanguagesSection.IsEnabled = _settings.UseTextRecognition;
        TesseractLanguagesSection.Opacity = _settings.UseTextRecognition ? 1 : 0.55;

        if (installed.Count == 0)
        {
            TesseractLanguagesPanel.Visibility = Visibility.Collapsed;
            TesseractNoLanguagesText.Visibility = Visibility.Visible;
            return;
        }

        TesseractLanguagesPanel.Visibility = Visibility.Visible;
        TesseractNoLanguagesText.Visibility = Visibility.Collapsed;

        var active = Tesseract.ResolveLanguages(_settings.TextRecognitionLanguages, installed)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Order by friendly display name so languages are easy to scan.
        var sorted = installed
            .Select(code => (Code: code, Label: Tesseract.LanguageDisplayName(code)))
            .OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Code, StringComparer.OrdinalIgnoreCase);

        foreach (var (code, label) in sorted)
        {
            var box = new CheckBox
            {
                Content = label,
                Tag = code,
                ToolTip = code,
                IsChecked = active.Contains(code),
                MinWidth = 0,
                Margin = new Thickness(0, 0, 16, 4),
            };
            box.Click += TesseractLanguage_Click;
            TesseractLanguagesPanel.Children.Add(box);
        }
    }

    private void TesseractLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox clicked)
            return;

        var checkedCodes = TesseractLanguagesPanel.Children
            .OfType<CheckBox>()
            .Where(box => box.IsChecked == true && box.Tag is string)
            .Select(box => (string)box.Tag)
            .ToList();

        // At least one language stays ticked so Tesseract always has something to run with.
        if (checkedCodes.Count == 0)
        {
            clicked.IsChecked = true;
            return;
        }

        _settings.TextRecognitionLanguages = checkedCodes;
        Publish();
    }

    private void UseTextRecognition_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        _settings.UseTextRecognition = UseTextRecognitionCheck.IsChecked == true;
        TesseractLanguagesSection.IsEnabled = _settings.UseTextRecognition;
        TesseractLanguagesSection.Opacity = _settings.UseTextRecognition ? 1 : 0.55;
        _diagnostics = null;
        Publish();
        RefreshButtons();
    }

    private void GetTesseract_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Tesseract.DownloadPage) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Log.Write($"Couldn't open the Tesseract download page: {ex.Message}");
            MessageBox.Show(this, $"Couldn't open your browser. Visit {Tesseract.DownloadPage} to download Tesseract.", "Circularity");
        }
    }

    private void LocateTesseract_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Locate Tesseract (tesseract.exe)",
            Filter = "Tesseract (tesseract.exe)|tesseract.exe",
            CheckFileExists = true,
        };
        if (_settings.TesseractPath != null
            && Path.GetDirectoryName(_settings.TesseractPath) is { } dir
            && Directory.Exists(dir))
        {
            dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) != true)
            return;

        if (!Tesseract.IsValidChosenPath(dialog.FileName))
        {
            MessageBox.Show(this, "Pick tesseract.exe from Tesseract's folder.", "Circularity");
            return;
        }

        _settings.TesseractPath = dialog.FileName;
        _settings.UseTextRecognition = true;
        Tesseract.InvalidateCache();
        _diagnostics = null;
        Publish();
        RefreshTesseract(bypassCache: true);
        RefreshButtons();
    }

    private void ClearTesseractPath_Click(object sender, RoutedEventArgs e)
    {
        _settings.TesseractPath = null;
        Tesseract.InvalidateCache();
        _diagnostics = null;
        Publish();
        RefreshTesseract(bypassCache: true);
        RefreshButtons();
    }
}
