using System;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using QRCoder;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SteamKit2.Authentication;

namespace FModel.Services.Steam;

internal sealed class SteamLoginWindow : AdonisUI.Controls.AdonisWindow, IAuthenticator
{
    private AuthPollResult qrResult;
    private string selectedSession;
    private readonly TextBox input = new();
    private readonly PasswordBox secret = new();

    private SteamLoginWindow(string label, bool password)
    {
        Title = "FModel • Steam";
        Width = 390;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) });
        panel.Children.Add(input);
        if (password)
        {
            panel.Children.Add(new TextBlock { Text = "Password", Margin = new Thickness(0,12,0,6) });
            panel.Children.Add(secret);
            var reuse = new Button { Content = "Выбрать steam_token.json из TotFastGrabber…", Margin = new Thickness(0,12,0,0) };
            reuse.Click += (_, _) =>
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Steam session|steam_token.json", Title = "TotFastGrabber" };
                if (picker.ShowDialog(this) != true) return;
                selectedSession = picker.FileName;
                DialogResult = true;
            };
            panel.Children.Add(reuse);
        }
        var ok = new Button { Content = "Continue", IsDefault = true, Margin = new Thickness(0,16,0,0) };
        ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text) && (!password || secret.Password.Length > 0)) DialogResult = true; };
        panel.Children.Add(ok);
        Content = panel;
        Loaded += (_, _) => input.Focus();
    }

    internal static byte[] RenderQr(string challenge)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(challenge, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(6);
    }

    private void AttachQr(SteamAuthentication authentication)
    {
        Width = 660;
        var left = (StackPanel)Content;
        Content = null;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(252) });
        grid.Children.Add(left);
        var right = new StackPanel { Margin = new Thickness(12,20,24,20) };
        Grid.SetColumn(right, 1);
        var image = new Image { Width = 204, Height = 204 };
        var label = new TextBlock { Text = "Получение QR-кода…", TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,0) };
        right.Children.Add(image);
        right.Children.Add(label);
        grid.Children.Add(right);
        Content = grid;
        var stop = new CancellationTokenSource();
        Closed += (_, _) => stop.Cancel();
        Loaded += async (_, _) =>
        {
            try
            {
                qrResult = await Task.Run(async () =>
                {
                    var auth = await authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
                    {
                        IsPersistentSession = true, DeviceFriendlyName = "FModel Windows"
                    }).WaitAsync(stop.Token);
                    void Update()
                    {
                        if (stop.IsCancellationRequested) return;
                        var bytes = RenderQr(auth.ChallengeURL);
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (stop.IsCancellationRequested) return;
                            using var stream = new MemoryStream(bytes);
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.StreamSource = stream;
                            bitmap.EndInit();
                            bitmap.Freeze();
                            image.Source = bitmap;
                            label.Text = "Отсканируйте код в Steam Guard на телефоне и подтвердите вход";
                        });
                    }
                    auth.ChallengeURLChanged = Update;
                    Update();
                    return await auth.PollingWaitForResultAsync(stop.Token);
                });
                if (!stop.IsCancellationRequested) DialogResult = true;
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
            catch (Exception)
            {
                image.Source = null;
                label.Text = "QR-код недоступен. Откройте вход заново или используйте пароль.";
            }
        };
    }

    internal static (string Name, string Password, IAuthenticator Guard, string SessionFile, AuthPollResult Qr) Prompt(string error, SteamAuthentication authentication) =>
        Application.Current.Dispatcher.Invoke(() =>
        {
            var dialog = new SteamLoginWindow((error == null ? "" : error + "\n\n") +
                "Логин Steam (имя аккаунта, не никнейм)", true);
            dialog.AttachQr(authentication);
            if (dialog.ShowDialog() != true) throw new OperationCanceledException();
            var result = (dialog.input.Text.Trim(), dialog.secret.Password, (IAuthenticator)dialog, dialog.selectedSession, dialog.qrResult);
            dialog.secret.Clear();
            return result;
        });

    private static Task<string> Code(string label, bool retry) => Application.Current.Dispatcher.InvokeAsync(() =>
    {
        var dialog = new SteamLoginWindow((retry ? "Invalid code. " : "") + label, false);
        return dialog.ShowDialog() == true ? dialog.input.Text.Trim() : throw new OperationCanceledException();
    }).Task;

    public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) => Code("Steam Guard mobile code", previousCodeWasIncorrect);
    public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) => Code($"Steam Guard code sent to {email}", previousCodeWasIncorrect);
    public Task<bool> AcceptDeviceConfirmationAsync() => Task.FromResult(false);
}
