using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.WinForms;

namespace GalTool.Desktop;

internal sealed class MainForm : Form
{
    private readonly WebView2 _view;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Uri StartUrl { get; set; } = null!;

    public MainForm(string dataDir)
    {
        Text = "GalTool";
        Size = new Size(1360, 860);
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0b, 0x0d, 0x14);
        _view = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = BackColor,
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(dataDir, "webview2")
            }
        };
        Controls.Add(_view);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int DwmwaUseImmersiveDarkMode = 20;
        int enabled = 1;
        DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await _view.EnsureCoreWebView2Async();
            if (IsDisposed || Disposing) return;
            _view.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _view.CoreWebView2.Navigate(StartUrl.AbsoluteUri);
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing) return;
            MessageBox.Show(this, ex.Message, "GalTool - WebView2", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    public DialogSelection PickFolder(DialogOptions? options) => Invoke(() =>
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = options?.Title ?? "Select a folder", UseDescriptionForTitle = true
        };
        return dialog.ShowDialog(this) == DialogResult.OK
            ? new DialogSelection(false, dialog.SelectedPath) : new DialogSelection(true, null);
    });

    public DialogSelection PickFile(DialogOptions? options) => Invoke(() =>
    {
        using var dialog = new OpenFileDialog
        {
            Title = options?.Title ?? "Select a file", Filter = options?.Filter ?? "All files (*.*)|*.*",
            RestoreDirectory = true
        };
        return dialog.ShowDialog(this) == DialogResult.OK
            ? new DialogSelection(false, dialog.FileName) : new DialogSelection(true, null);
    });

    public DialogSelection PickSaveFile(string? title, string? defaultFileName, string? filter, string? initialDir) => Invoke(() =>
    {
        using var dialog = new SaveFileDialog
        {
            Title = title ?? "保存文件",
            FileName = string.IsNullOrWhiteSpace(defaultFileName) ? "composed.png" : defaultFileName,
            Filter = filter ?? "PNG 图片 (*.png)|*.png|所有文件 (*.*)|*.*",
            DefaultExt = "png",
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true
        };
        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
            dialog.InitialDirectory = initialDir;
        return dialog.ShowDialog(this) == DialogResult.OK
            ? new DialogSelection(false, dialog.FileName) : new DialogSelection(true, null);
    });

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

internal record DialogOptions(string? Title, string? Filter);
internal record DialogSelection(bool Cancelled, string? Path);
