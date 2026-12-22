using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AkashicRecords.App.Sync;
using AkashicRecords.Sync;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

public sealed class Models3DView : UserControl
{
    private const long PreviewLimit = 512L * 1024 * 1024;
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly GlbViewport _viewport = new();
    private readonly Button _saveButton;
    private readonly Button _refreshButton;
    private List<Hub3DModel> _models = [];
    private Hub3DModel? _selected;
    private bool _refreshing;
    private int _selectionGeneration;
    private CancellationTokenSource? _selectionDownload;

    public Models3DView()
    {
        var root = new DockPanel();
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _refreshButton = Button("↻ Actualiser", "SecondaryPillButtonStyle", async () => await RefreshAsync());
        DockPanel.SetDock(_refreshButton, Dock.Left);
        toolbar.Children.Add(_refreshButton);
        toolbar.Children.Add(_status);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var listBorder = new Border
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 12, 0),
            Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        listBorder.SetResourceReference(Border.BackgroundProperty, "Surface1Brush");
        listBorder.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        body.Children.Add(listBorder);

        var panel = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _saveButton = Button("Télécharger une copie…", "SecondaryPillButtonStyle", async () => await SaveSelectedAsync());
        _saveButton.IsEnabled = false;
        DockPanel.SetDock(_saveButton, Dock.Right);
        header.Children.Add(_saveButton);
        header.Children.Add(_title);
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(_viewport);
        Grid.SetColumn(panel, 1);
        body.Children.Add(panel);
        root.Children.Add(body);

        Content = root;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true) await RefreshAsync();
        };
        _title.Text = "Modèles 3D";
        _status.Text = "Choisis un modèle Blender ou GLB sur le serveur.";
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        _refreshButton.IsEnabled = false;
        _status.Text = "Lecture de la liste des modèles…";
        try
        {
            var settings = SyncService.Instance.Settings;
            if (!settings.IsPaired)
            {
                _selectionGeneration++;
                _selectionDownload?.Cancel();
                _selectionDownload = null;
                Mouse.OverrideCursor = null;
                _models = [];
                _selected = null;
                BuildList();
                ShowEmptyViewer();
                _status.Text = "Cet ordinateur n’est pas relié au serveur.";
                _saveButton.IsEnabled = false;
                return;
            }

            using var hub = new HubClient(settings.HubUrl, settings.Token);
            var listing = await hub.ThreeDModelsAsync();
            _models = listing.Models;
            if (_selected is not null && _models.All(m => m.Id != _selected.Id))
            {
                _selectionGeneration++;
                _selectionDownload?.Cancel();
                _selectionDownload = null;
                Mouse.OverrideCursor = null;
                _selected = null;
                ShowEmptyViewer();
            }
            BuildList();
            _saveButton.IsEnabled = _selected is not null &&
                (!_selected.Path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase) || _selected.Size <= PreviewLimit);
            _status.Text = !listing.Configured
                ? "Le dossier des modèles 3D n’est pas encore configuré sur le serveur."
                : listing.Models.Count == 0 ? "Aucun fichier Blender ou GLB dans le dossier du serveur."
                : $"{listing.Models.Count:N0} modèle(s) 3D disponibles · convertis et téléchargés uniquement à la demande.";
            if (_selected is null) ShowEmptyViewer();
        }
        catch (HubException e)
        {
            _status.Text = e.Message;
        }
        finally
        {
            _refreshing = false;
            _refreshButton.IsEnabled = true;
        }
    }

    private void BuildList()
    {
        _list.Children.Clear();
        foreach (var model in _models)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = model.Path,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = FontWeights.SemiBold,
                ToolTip = model.Path,
            }.Themed("TextBrush"));
            text.Children.Add(new TextBlock
            {
                Text = Size(model.Size),
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0),
            }.Themed("TextMutedBrush"));

            var row = new Button
            {
                Content = text,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 4),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
            };
            if (_selected?.Id == model.Id) row.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
            row.Click += async (_, _) => await SelectAsync(model);
            _list.Children.Add(row);
        }
    }

    private async Task SelectAsync(Hub3DModel model)
    {
        var generation = ++_selectionGeneration;
        var download = new CancellationTokenSource();
        _selectionDownload?.Cancel();
        _selectionDownload = download;
        _selected = model;
        BuildList();
        _title.Text = model.Path;
        _saveButton.IsEnabled = true;
        _viewport.Clear();
        try
        {
            if (model.Size > PreviewLimit)
            {
                if (model.Path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase))
                {
                    _saveButton.IsEnabled = false;
                    _status.Text = "Ce fichier Blender dépasse la limite de conversion de 512 Mo.";
                }
                else
                {
                    _status.Text = "Ce GLB dépasse la limite d’aperçu de 512 Mo. La copie reste téléchargeable.";
                }
                return;
            }

            _status.Text = TransferStatus(model);
            Mouse.OverrideCursor = Cursors.Wait;
            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AkashicRecords", "3d-models", model.Id + ".glb");
            using var hub = NewHubClient();
            if (hub is null) { _status.Text = "Cet ordinateur n’est plus relié au serveur."; return; }
            if (!File.Exists(cache) || new FileInfo(cache).Length == 0)
            {
                var downloaded = await hub.Download3DModelAsync(model, cache, download.Token);
                if (generation != _selectionGeneration) return;
                if (!downloaded)
                {
                    _status.Text = "Ce modèle n’est plus disponible sur le serveur. Actualise la liste.";
                    return;
                }
            }

            if (generation != _selectionGeneration) return;
            _status.Text = "Préparation de l’aperçu 3D…";
            var loaded = await Task.Run(() => GlbViewport.Read(cache));
            if (generation != _selectionGeneration) return;
            _viewport.ShowModel(loaded.Model, loaded.Bounds);
            _status.Text = "Glisse pour tourner · molette pour zoomer.";
        }
        catch (HubException e)
        {
            if (generation == _selectionGeneration) _status.Text = e.Message;
        }
        catch (UnauthorizedAccessException e)
        {
            if (generation == _selectionGeneration) _status.Text = "Accès au fichier GLB refusé : " + e.Message;
        }
        catch (InvalidDataException e)
        {
            if (generation == _selectionGeneration) _status.Text = "Aperçu impossible : " + e.Message;
        }
        catch (IOException e)
        {
            if (generation == _selectionGeneration) _status.Text = "Lecture du fichier GLB impossible : " + e.Message;
        }
        catch (ArgumentException e)
        {
            if (generation == _selectionGeneration) _status.Text = "Le fichier GLB contient des valeurs invalides : " + e.Message;
        }
        finally
        {
            if (ReferenceEquals(_selectionDownload, download))
            {
                _selectionDownload = null;
                Mouse.OverrideCursor = null;
            }
            download.Dispose();
        }
    }

    private async Task SaveSelectedAsync()
    {
        if (_selected is not { } model) return;
        if (model.Path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase) && model.Size > PreviewLimit)
        {
            _status.Text = "Ce fichier Blender dépasse la limite de conversion de 512 Mo.";
            return;
        }
        var dialog = new SaveFileDialog
        {
            FileName = Path.ChangeExtension(Path.GetFileName(model.Path), ".glb"),
            Filter = "Modèle GLB|*.glb",
            DefaultExt = ".glb",
            AddExtension = true,
        };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        _status.Text = TransferStatus(model);
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            using var hub = NewHubClient();
            if (hub is null) return;
            _status.Text = await hub.Download3DModelAsync(model, dialog.FileName)
                ? "Copie téléchargée."
                : "Ce modèle n’est plus disponible sur le serveur. Actualise la liste.";
        }
        catch (HubException e)
        {
            _status.Text = e.Message;
        }
        catch (IOException e)
        {
            _status.Text = "Écriture du fichier impossible : " + e.Message;
        }
        catch (UnauthorizedAccessException e)
        {
            _status.Text = "Accès au fichier de destination refusé : " + e.Message;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private static HubClient? NewHubClient()
    {
        var settings = SyncService.Instance.Settings;
        return settings.IsPaired ? new HubClient(settings.HubUrl, settings.Token) : null;
    }

    private void ShowEmptyViewer()
    {
        _title.Text = "Modèles 3D";
        _viewport.Clear();
    }

    private Button Button(string text, string style, Func<Task> click)
    {
        var button = new Button { Content = text, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 8, 0) };
        button.SetResourceReference(Control.StyleProperty, style);
        button.Click += async (_, _) => await click();
        return button;
    }

    private static string Size(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):0.0} Go"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0} Mo" : $"{bytes / 1024d:0} Ko";

    private static string TransferStatus(Hub3DModel model) =>
        model.Path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase)
            ? $"Conversion en GLB puis transfert de « {model.Path} »…"
            : $"Transfert de « {model.Path} »…";
}

internal static class Models3DTextExtensions
{
    public static TextBlock Themed(this TextBlock text, string resource)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return text;
    }
}
