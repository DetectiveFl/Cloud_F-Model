using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace FModel.Services.Steam;

internal sealed class ManifestWindow : AdonisUI.Controls.AdonisWindow
{
    public bool SelectLocalGame { get; private set; }
    private readonly TextBox app = new(), depot = new(), branch = new(), key = new(), id = new();
    private readonly ComboBox presets = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,12) };
    private readonly StackPanel form = new() { Margin = new Thickness(24) };

    public ManifestWindow(Window owner)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "Steam Cloud Manifest";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        Content = form;
        var o = SteamOptions.Load();
        Field("App ID", app, o.App.ToString());
        Field("Depot ID", depot, o.Depot.ToString());
        Field("Branch", branch, o.Branch);
        Field("AES Key", key, o.Key);
        Field("Manifest", presets);
        Field("Manifest ID", id, o.Id == 0 ? "" : o.Id.ToString());
        presets.SelectionChanged += (_, _) => { if (presets.SelectedItem is Preset p) id.Text = p.manifestId; };
        Populate(o);
        foreach (var box in new[] { app, depot, branch })
            box.TextChanged += (_, _) =>
            {
                presets.Items.Clear();
                id.Clear();
                try { Populate(Options()); }
                catch (Exception ex) { status.Text = ex.Message; }
            };
        form.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        form.Children.Add(buttons);
        var local = new Button { Content = "Local Game…", Margin = new Thickness(0,0,10,0) };
        local.Click += (_, _) => { SelectLocalGame = true; DialogResult = false; };
        buttons.Children.Add(local);
        var fetch = new Button { Content = "Fetch Latest", Margin = new Thickness(0,0,10,0) };
        fetch.Click += async (_, _) =>
        {
            try
            {
                form.IsEnabled = false;
                status.Text = "Steam PICS…";
                var o = Options();
                var current = await SteamCloud.Latest(o);
                Populate(o with { Id = current });
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { form.IsEnabled = true; }
        };
        buttons.Children.Add(fetch);
        var ok = new Button { Content = "Apply", IsDefault = true, MinWidth = 94 };
        ok.Click += (_, _) =>
        {
            try
            {
                var o = Options();
                var text = id.Text.Trim();
                if (text.Length != 0)
                {
                    if (!ulong.TryParse(text, out var value) || value == 0) throw new FormatException("Invalid Manifest ID");
                    o = o with { Id = value };
                }
                if (o.Key.Length != 66 || !o.Key.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !o.Key.Skip(2).All(Uri.IsHexDigit))
                    throw new FormatException("Expected 0x and 64 hex digits");
                o.Save();
                DialogResult = true;
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        buttons.Children.Add(ok);
    }

    private SteamOptions Options()
    {
        if (!uint.TryParse(app.Text, out var a) || !uint.TryParse(depot.Text, out var d) || a == 0 || d == 0 ||
            string.IsNullOrWhiteSpace(branch.Text) || branch.Text.Length > 64) throw new FormatException("Check App ID, Depot ID and Branch");
        return new(a, d, branch.Text.Trim(), key.Text.Trim());
    }

    private void Populate(SteamOptions o)
    {
        presets.Items.Clear();
        presets.Items.Add(new Preset("Auto-detect", ""));
        foreach (var p in o.Read()) presets.Items.Add(p);
        var text = o.Id == 0 ? "" : o.Id.ToString();
        presets.SelectedItem = presets.Items.Cast<Preset>().FirstOrDefault(p => p.manifestId == text);
        id.Text = text;
        status.Text = $"Auto-detect checks every 3 seconds. Leave ID empty to follow the latest manifest.\nCurrently mounted: {(SteamCloud.Current == 0 ? "—" : SteamCloud.Current.ToString())}";
    }

    private void Field(string title, Control control, string value = "")
    {
        form.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0,8,0,4) });
        if (control is TextBox box) box.Text = value;
        form.Children.Add(control);
    }
}
