using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VfToVo;

public sealed record TrackOption(MediaTrack? Track, string Name, string Details);

public sealed class MainWindow : Window
{
    private const string VideoFilter = "Vidéos|*.mkv;*.mp4;*.avi;*.mov;*.m4v;*.ts;*.webm;*.wmv;*.mpg;*.mpeg;*.m2ts|Tous les fichiers|*.*";
    private const string Caution = "\uE7BA";
    private const string Info = "\uE946";

    private readonly Grid emptyFilm = new() { MinHeight = 132 };
    private readonly Rectangle dropOutline = new() { RadiusX = 8, RadiusY = 8, StrokeThickness = 1.5,
        StrokeDashArray = [4, 3], Fill = Brushes.Transparent };
    private readonly Border filmCard;
    private readonly TextBlock filmName = Label("", size: 15, bold: true, wrap: false);
    private readonly TextBlock filmDetails = Label("", "TextFillColorSecondaryBrush", 13, wrap: false);
    private readonly TextBlock filmFolder = Label("", "TextFillColorTertiaryBrush", 12, wrap: false);
    private readonly Button browse = CreateButton("\uE8B7", "Parcourir…");
    private readonly Button change = CreateButton("\uE8B7", "Changer…");

    private readonly StackPanel settings = new() { Visibility = Visibility.Collapsed };
    private readonly ComboBox audio = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox subtitles = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel audioHints = new();
    private readonly StackPanel subtitleHints = new();
    private readonly TextBox destination = new();
    private readonly Button saveAs = CreateButton("\uE74E", "Enregistrer sous…");
    private readonly TextBlock outputFolder = Label("", "TextFillColorTertiaryBrush", 12, wrap: false);
    private readonly DockPanel outputProblem;
    private readonly TextBlock outputProblemText;

    private readonly Border errorBar = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
        Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 20, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock errorTitle = Label("", bold: true);
    private readonly TextBlock errorMessage = Label("", "TextFillColorSecondaryBrush", 13);

    private readonly TextBlock statusIcon = Glyph("", 14);
    private readonly TextBlock status = Label("Aucun film sélectionné.", wrap: true);
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 100, Margin = new Thickness(0, 10, 0, 0),
        Visibility = Visibility.Collapsed };
    private readonly Button openFolder = CreateButton("\uE838", "Ouvrir le dossier");
    private readonly Button cancel = CreateButton(null, "Annuler");
    private readonly Button convert = CreateButton(null, "Convertir", accent: true);

    private readonly Stopwatch elapsed = new();
    private string outputDirectory = "";
    private MediaInfo? media;
    private CancellationTokenSource? operation;
    private bool closeAfterCancellation;
    private string? completedPath;

    public MainWindow(string? initialFile)
    {
        SetResourceReference(StyleProperty, typeof(Window));
        Title = "VF to VO";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/VfToVo.ico"));
        Width = 720;
        Height = 720;
        MinWidth = 560;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        TaskbarItemInfo = new TaskbarItemInfo();

        var page = new StackPanel { Margin = new Thickness(28, 20, 28, 24) };
        page.Children.Add(Label("VF to VO", size: 22, bold: true));
        var intro = Label("Choisissez la langue et les sous-titres lus par défaut. La vidéo est copiée sans réencodage " +
            "et le film d'origine n'est pas modifié.", "TextFillColorSecondaryBrush", 13);
        intro.Margin = new Thickness(0, 4, 0, 0);
        page.Children.Add(intro);

        page.Children.Add(SectionTitle("Film"));
        page.Children.Add(BuildFilmArea(out filmCard));

        settings.Children.Add(SectionTitle("Lecture par défaut"));
        settings.Children.Add(Card(BuildTrackGrid()));
        settings.Children.Add(SectionTitle("Fichier créé"));
        outputProblem = Hint(Caution, "SystemFillColorCautionBrush", "", out outputProblemText);
        settings.Children.Add(Card(BuildOutputGrid()));
        page.Children.Add(settings);
        page.Children.Add(BuildErrorBar());

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var footer = BuildFooter();
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        Content = root;

        AutomationProperties.SetAutomationId(filmName, "SourceFile");
        AutomationProperties.SetAutomationId(destination, "OutputFile");
        AutomationProperties.SetAutomationId(audio, "AudioTrack");
        AutomationProperties.SetAutomationId(subtitles, "SubtitleTrack");
        AutomationProperties.SetAutomationId(browse, "Browse");
        AutomationProperties.SetAutomationId(convert, "Convert");
        AutomationProperties.SetAutomationId(cancel, "Cancel");
        AutomationProperties.SetAutomationId(status, "Status");
        AutomationProperties.SetName(audio, "Piste audio par défaut");
        AutomationProperties.SetName(subtitles, "Sous-titres par défaut");
        AutomationProperties.SetName(destination, "Nom du fichier créé");

        browse.ToolTip = change.ToolTip = "Choisir un film (Ctrl+O)";
        saveAs.ToolTip = "Choisir le dossier et le nom du fichier créé";
        browse.Click += async (_, _) => await BrowseAsync();
        change.Click += async (_, _) => await BrowseAsync();
        saveAs.Click += (_, _) => ChooseOutput();
        destination.TextChanged += (_, _) => UpdateOutput();
        convert.Click += async (_, _) => await ConvertAsync();
        cancel.Click += (_, _) =>
        {
            operation?.Cancel();
            SetStatus("Annulation…");
        };
        openFolder.Click += (_, _) =>
        {
            if (completedPath is not null) Process.Start(new ProcessStartInfo("explorer.exe")
                { Arguments = $"/select,\"{completedPath}\"", UseShellExecute = true });
        };
        PreviewKeyDown += async (_, eventArgs) =>
        {
            if (eventArgs.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control && operation is null)
            {
                eventArgs.Handled = true;
                await BrowseAsync();
            }
        };
        Closing += (_, eventArgs) =>
        {
            if (operation is null) return;
            eventArgs.Cancel = true;
            if (MessageBox.Show(this, "Une opération est en cours. L'arrêter et fermer ?", "VF to VO", MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                closeAfterCancellation = true;
                operation.Cancel();
            }
        };
        AllowDrop = true;
        DragEnter += (_, eventArgs) => HandleDrag(eventArgs);
        DragOver += (_, eventArgs) => HandleDrag(eventArgs);
        DragLeave += (_, _) => HighlightDrop(false);
        Drop += async (_, eventArgs) =>
        {
            HighlightDrop(false);
            if (operation is null && eventArgs.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                await LoadFileAsync(files[0]);
        };
        Loaded += async (_, _) =>
        {
            if (initialFile is not null) await LoadFileAsync(initialFile);
            else browse.Focus();
        };
        ShowFilm(null);
        SetBusy(false);
    }

    #region Layout

    private Grid BuildFilmArea(out Border card)
    {
        dropOutline.SetResourceReference(Shape.StrokeProperty, "ControlStrongStrokeColorDefaultBrush");
        var prompt = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16) };
        var icon = Glyph("\uE714", 28, "TextFillColorTertiaryBrush");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        prompt.Children.Add(icon);
        var dropText = Label("Glissez un film ici", "TextFillColorSecondaryBrush");
        dropText.HorizontalAlignment = HorizontalAlignment.Center;
        dropText.Margin = new Thickness(0, 8, 0, 10);
        prompt.Children.Add(dropText);
        browse.HorizontalAlignment = HorizontalAlignment.Center;
        prompt.Children.Add(browse);
        emptyFilm.Children.Add(dropOutline);
        emptyFilm.Children.Add(prompt);

        var loaded = new Grid();
        loaded.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        loaded.ColumnDefinitions.Add(new ColumnDefinition());
        loaded.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center, Child = Glyph("\uE714", 20, "AccentTextFillColorPrimaryBrush") };
        ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
        badge.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        loaded.Children.Add(badge);
        var text = new StackPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(filmName);
        filmDetails.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(filmDetails);
        filmFolder.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(filmFolder);
        Grid.SetColumn(text, 1);
        loaded.Children.Add(text);
        change.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(change, 2);
        loaded.Children.Add(change);
        card = Card(loaded);

        var area = new Grid();
        area.Children.Add(emptyFilm);
        area.Children.Add(card);
        return area;
    }

    private Grid BuildTrackGrid()
    {
        var itemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <DockPanel LastChildFill="True">
                <TextBlock Text="{Binding Name}" />
                <TextBlock Text="{Binding Details}" Margin="10,0,0,0" TextTrimming="CharacterEllipsis" Opacity="0.65" />
              </DockPanel>
            </DataTemplate>
            """);
        audio.ItemTemplate = subtitles.ItemTemplate = itemTemplate;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        AddRow(grid, "Audio", audio, audioHints);
        AddRow(grid, "Sous-titres", subtitles, subtitleHints, top: 14);
        return grid;
    }

    private static void AddRow(Grid grid, string label, ComboBox field, StackPanel hints, double top = 0)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = Label(label);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0, top, 12, 0);
        field.Margin = new Thickness(0, top, 0, 0);
        Grid.SetRow(title, row);
        Grid.SetRow(field, row);
        Grid.SetColumn(field, 1);
        Grid.SetRow(hints, row + 1);
        Grid.SetColumn(hints, 1);
        grid.Children.Add(title);
        grid.Children.Add(field);
        grid.Children.Add(hints);
    }

    private Grid BuildOutputGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        destination.VerticalContentAlignment = VerticalAlignment.Center;
        grid.Children.Add(destination);
        saveAs.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(saveAs, 1);
        grid.Children.Add(saveAs);
        outputFolder.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(outputFolder, 1);
        Grid.SetColumnSpan(outputFolder, 2);
        grid.Children.Add(outputFolder);
        outputProblem.Visibility = Visibility.Collapsed;
        Grid.SetRow(outputProblem, 2);
        Grid.SetColumnSpan(outputProblem, 2);
        grid.Children.Add(outputProblem);
        return grid;
    }

    private Border BuildErrorBar()
    {
        errorBar.SetResourceReference(Border.BackgroundProperty, "SystemFillColorCriticalBackgroundBrush");
        errorBar.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        var layout = new DockPanel();
        var icon = Glyph("\uEA39", 16, "SystemFillColorCriticalBrush");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);
        layout.Children.Add(icon);
        var text = new StackPanel();
        text.Children.Add(errorTitle);
        errorMessage.Margin = new Thickness(0, 4, 0, 0);
        text.Children.Add(new ScrollViewer { Content = errorMessage, MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        layout.Children.Add(text);
        errorBar.Child = layout;
        return errorBar;
    }

    private Border BuildFooter()
    {
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(28, 14, 28, 14) };
        footer.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        var statusLine = new DockPanel();
        statusIcon.Margin = new Thickness(0, 0, 8, 0);
        statusIcon.VerticalAlignment = VerticalAlignment.Center;
        statusLine.Children.Add(statusIcon);
        statusLine.Children.Add(status);
        left.Children.Add(statusLine);
        left.Children.Add(progress);
        grid.Children.Add(left);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        convert.IsDefault = true;
        convert.MinWidth = cancel.MinWidth = 110;
        cancel.IsCancel = true;
        foreach (var button in new[] { openFolder, cancel, convert })
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(button);
        }
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        footer.Child = grid;
        return footer;
    }

    private static TextBlock SectionTitle(string text)
    {
        var title = Label(text, bold: true);
        title.Margin = new Thickness(0, 20, 0, 8);
        return title;
    }

    private static Border Card(UIElement child)
    {
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Padding = new Thickness(16), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private static TextBlock Label(string text, string brush = "TextFillColorPrimaryBrush", double size = 14,
        bool bold = false, bool wrap = true)
    {
        var block = new TextBlock { Text = text, FontSize = size };
        if (bold) block.FontWeight = FontWeights.SemiBold;
        if (wrap) block.TextWrapping = TextWrapping.Wrap;
        else block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static TextBlock Glyph(string glyph, double size, string? brush = null)
    {
        var block = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "SymbolThemeFontFamily");
        if (brush is not null) block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static DockPanel Hint(string glyph, string brush, string text, out TextBlock textBlock)
    {
        var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var icon = Glyph(glyph, 13, brush);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 8, 0);
        line.Children.Add(icon);
        textBlock = Label(text, "TextFillColorSecondaryBrush", 13);
        line.Children.Add(textBlock);
        return line;
    }

    private static Button CreateButton(string? glyph, string text, bool accent = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph is not null)
        {
            var icon = Glyph(glyph, 14);
            icon.Margin = new Thickness(0, 0, 8, 0);
            content.Children.Add(icon);
        }
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content };
        if (accent) button.SetResourceReference(StyleProperty, "AccentButtonStyle");
        AutomationProperties.SetName(button, text.TrimEnd('…'));
        return button;
    }

    #endregion

    #region State

    private void ShowFilm(string? path, string details = "")
    {
        emptyFilm.Visibility = path is null ? Visibility.Visible : Visibility.Collapsed;
        filmCard.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        if (path is null) return;
        filmName.Text = Path.GetFileName(path);
        filmName.ToolTip = path;
        filmDetails.Text = details;
        filmFolder.Text = Path.GetDirectoryName(path);
        filmFolder.ToolTip = filmFolder.Text;
    }

    private void HandleDrag(DragEventArgs eventArgs)
    {
        var accepted = operation is null && eventArgs.Data.GetDataPresent(DataFormats.FileDrop);
        eventArgs.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        eventArgs.Handled = true;
        HighlightDrop(accepted);
    }

    private void HighlightDrop(bool active)
    {
        var stroke = active ? "AccentFillColorDefaultBrush" : "ControlStrongStrokeColorDefaultBrush";
        dropOutline.SetResourceReference(Shape.StrokeProperty, stroke);
        filmCard.SetResourceReference(Border.BorderBrushProperty, active ? stroke : "CardStrokeColorDefaultBrush");
        if (active) dropOutline.SetResourceReference(Shape.FillProperty, "SubtleFillColorSecondaryBrush");
        else dropOutline.Fill = Brushes.Transparent;
    }

    private void SetStatus(string text, bool? success = null)
    {
        status.Text = text;
        statusIcon.Visibility = success is null ? Visibility.Collapsed : Visibility.Visible;
        statusIcon.Text = success == true ? "\uE73E" : "\uEA39";
        statusIcon.SetResourceReference(TextBlock.ForegroundProperty,
            success == true ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
    }

    private void ShowError(string title, string message)
    {
        errorTitle.Text = title;
        errorMessage.Text = message.Trim();
        errorBar.Visibility = Visibility.Visible;
    }

    private void SetBusy(bool busy, bool indeterminate = false)
    {
        browse.IsEnabled = change.IsEnabled = saveAs.IsEnabled = destination.IsEnabled = !busy;
        audio.IsEnabled = !busy && media?.Audio.Count > 0;
        subtitles.IsEnabled = !busy && media?.Subtitles.Count > 0;
        cancel.IsEnabled = busy;
        cancel.Visibility = progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = busy && indeterminate;
        if (busy) openFolder.Visibility = Visibility.Collapsed;
        TaskbarItemInfo.ProgressState = !busy ? TaskbarItemProgressState.None
            : indeterminate ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal;
        UpdateOutput();
    }

    private void FinishOperation()
    {
        operation?.Dispose();
        operation = null;
        SetBusy(false);
        if (closeAfterCancellation) Close();
    }

    private string? OutputPath(out string? problem)
    {
        problem = null;
        var name = destination.Text.Trim();
        if (name.Length == 0)
        {
            problem = "Indiquez un nom de fichier.";
            return null;
        }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            problem = "Le nom ne peut pas contenir les caractères \\ / : * ? \" < > |";
            return null;
        }
        if (!name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)) name += ".mkv";
        var path = Path.Combine(outputDirectory, name);
        if (media is not null && string.Equals(Path.GetFullPath(path), media.Path, StringComparison.OrdinalIgnoreCase))
        {
            problem = "Choisissez un nom différent de celui du film d'origine.";
            return null;
        }
        if (File.Exists(path))
        {
            if (!string.Equals(path, completedPath, StringComparison.OrdinalIgnoreCase))
                problem = "Un fichier portant ce nom existe déjà dans ce dossier.";
            return null;
        }
        return path;
    }

    private void UpdateOutput()
    {
        string? problem = null;
        var path = media is null ? null : OutputPath(out problem);
        outputProblemText.Text = problem ?? "";
        outputProblem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        outputFolder.Text = $"Enregistré dans {outputDirectory}";
        if (destination.Text.Trim() is { Length: > 0 } name && !name.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
            outputFolder.Text += " · l'extension .mkv sera ajoutée";
        outputFolder.ToolTip = outputDirectory;
        convert.IsEnabled = operation is null && path is not null;
    }

    #endregion

    #region Actions

    private async Task BrowseAsync()
    {
        if (operation is not null) return;
        var dialog = new OpenFileDialog { Title = "Choisir le film", Filter = VideoFilter };
        if (media is not null) dialog.InitialDirectory = Path.GetDirectoryName(media.Path);
        if (dialog.ShowDialog(this) == true) await LoadFileAsync(dialog.FileName);
    }

    private void ChooseOutput()
    {
        var dialog = new SaveFileDialog { Title = "Enregistrer le film converti", Filter = "Matroska (*.mkv)|*.mkv",
            DefaultExt = ".mkv", AddExtension = true, FileName = destination.Text.Trim(),
            InitialDirectory = outputDirectory, OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        outputDirectory = Path.GetDirectoryName(dialog.FileName)!;
        destination.Text = Path.GetFileName(dialog.FileName);
        UpdateOutput();
    }

    private async Task LoadFileAsync(string file)
    {
        if (operation is not null) return;
        operation = new CancellationTokenSource();
        media = null;
        completedPath = null;
        audio.Items.Clear();
        subtitles.Items.Clear();
        errorBar.Visibility = openFolder.Visibility = settings.Visibility = Visibility.Collapsed;
        ShowFilm(file, "Analyse des pistes…");
        SetStatus("Analyse du film…");
        progress.Value = 0;
        SetBusy(true, true);
        try
        {
            media = await new MediaConverter().InspectAsync(file, operation.Token);
            ShowFilm(media.Path, Describe(media));
            outputDirectory = Path.GetDirectoryName(media.Path)!;
            destination.Text = $"{Path.GetFileNameWithoutExtension(media.Path)}.VO.mkv";
            FillTracks(media);
            settings.Visibility = Visibility.Visible;
            SetStatus(media.Audio.Count == 0 ? "Ce film n'a pas de piste audio." : "Prêt à convertir.");
        }
        catch (OperationCanceledException)
        {
            ShowFilm(null);
            SetStatus("Analyse annulée.");
        }
        catch (Exception error)
        {
            media = null;
            ShowFilm(null);
            SetStatus("Choisissez un autre film.");
            ShowError($"Impossible de lire « {Path.GetFileName(file)} »", error.Message);
        }
        finally { FinishOperation(); }
    }

    private void FillTracks(MediaInfo info)
    {
        for (var index = 0; index < info.Audio.Count; index++)
        {
            var option = Describe(info.Audio[index], index + 1);
            audio.Items.Add(option);
            if (option.Track == info.DefaultAudio) audio.SelectedItem = option;
        }
        subtitles.Items.Add(new TrackOption(null, "Aucun", ""));
        subtitles.SelectedIndex = 0;
        for (var index = 0; index < info.Subtitles.Count; index++)
        {
            var option = Describe(info.Subtitles[index], index + 1);
            subtitles.Items.Add(option);
            if (option.Track == info.DefaultSubtitle) subtitles.SelectedItem = option;
        }

        audioHints.Children.Clear();
        subtitleHints.Children.Clear();
        if (info.Audio.Count > 0 && !info.Audio.Any(track => track.IsEnglish))
            audioHints.Children.Add(Hint(Caution, "SystemFillColorCautionBrush",
                "Aucune piste anglaise détectée : vérifiez la langue choisie.", out _));
        if (info.Audio.Any(track => track.IsDts))
            audioHints.Children.Add(Hint(Info, "TextFillColorSecondaryBrush",
                "Les pistes DTS seront converties en AC3, lisible sur la plupart des téléviseurs.", out _));
        if (info.Subtitles.Count == 0)
            subtitleHints.Children.Add(Hint(Info, "TextFillColorSecondaryBrush", "Ce film ne contient pas de sous-titres.", out _));
        else if (info.DefaultSubtitle is null)
            subtitleHints.Children.Add(Hint(Caution, "SystemFillColorCautionBrush", "Aucun sous-titre français détecté.", out _));
        else if (info.DefaultSubtitle.IsForced)
            subtitleHints.Children.Add(Hint(Caution, "SystemFillColorCautionBrush",
                "Seuls des sous-titres français forcés sont disponibles.", out _));
    }

    private async Task ConvertAsync()
    {
        if (media is null || operation is not null) return;
        var output = OutputPath(out _);
        if (output is null) return;
        errorBar.Visibility = Visibility.Collapsed;
        completedPath = null;
        operation = new CancellationTokenSource();
        var token = operation.Token;
        progress.Value = 0;
        TaskbarItemInfo.ProgressValue = 0;
        SetBusy(true, media.Duration <= 0);
        SetStatus("Conversion en cours…");
        elapsed.Restart();
        var updates = new Progress<double>(value =>
        {
            progress.Value = value;
            TaskbarItemInfo.ProgressValue = value / 100;
            if (!token.IsCancellationRequested) SetStatus(ProgressText(value));
        });
        try
        {
            await new MediaConverter().ConvertAsync(media, output, (audio.SelectedItem as TrackOption)?.Track,
                (subtitles.SelectedItem as TrackOption)?.Track, updates, token);
            completedPath = output;
            SetStatus($"Terminé en {FormatDuration(elapsed.Elapsed.TotalSeconds)} : {Path.GetFileName(output)}", success: true);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Conversion annulée. Aucun fichier n'a été créé.");
        }
        catch (Exception error)
        {
            SetStatus("La conversion a échoué.", success: false);
            ShowError("La conversion a échoué", error.Message);
        }
        finally
        {
            elapsed.Stop();
            FinishOperation();
            if (completedPath is not null)
            {
                openFolder.Visibility = Visibility.Visible;
                openFolder.Focus();
            }
        }
    }

    private string ProgressText(double value)
    {
        var text = $"Conversion en cours… {value:0}\u00A0%";
        var seconds = elapsed.Elapsed.TotalSeconds;
        if (value < 2 || seconds < 5) return text;
        var remaining = seconds * (100 - value) / value;
        return text + (remaining < 60 ? " · moins d'une minute restante" : $" · encore {FormatDuration(remaining)} environ");
    }

    #endregion

    #region Formatting

    private static readonly Dictionary<string, string> LanguageNames = BuildLanguageNames();

    private static Dictionary<string, string> BuildLanguageNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.Name.Length == 0) continue;
            var name = char.ToUpper(culture.DisplayName[0], CultureInfo.CurrentUICulture) + culture.DisplayName[1..];
            names.TryAdd(culture.ThreeLetterISOLanguageName, name);
            names.TryAdd(culture.TwoLetterISOLanguageName, name);
        }
        // Matroska files often use ISO 639-2/B codes, which .NET does not know.
        string[][] bibliographic = [["fre", "fra"], ["ger", "deu"], ["dut", "nld"], ["chi", "zho"], ["cze", "ces"],
            ["gre", "ell"], ["per", "fas"], ["rum", "ron"], ["slo", "slk"], ["ice", "isl"], ["alb", "sqi"],
            ["arm", "hye"], ["baq", "eus"], ["geo", "kat"], ["mac", "mkd"], ["may", "msa"], ["wel", "cym"]];
        foreach (var pair in bibliographic)
            if (names.TryGetValue(pair[1], out var name)) names.TryAdd(pair[0], name);
        return names;
    }

    private static string LanguageName(string code)
    {
        var language = code.Split('-', '_')[0];
        if (language.Length == 0 || language.Equals("und", StringComparison.OrdinalIgnoreCase)) return "Langue inconnue";
        return LanguageNames.TryGetValue(language, out var name) ? name : language.ToUpperInvariant();
    }

    private static string CodecName(string codec) => codec.ToLowerInvariant() switch
    {
        "eac3" => "E-AC3",
        "truehd" => "TrueHD",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "subrip" => "SRT",
        "hdmv_pgs_subtitle" => "PGS",
        "dvd_subtitle" => "VobSub",
        "dvb_subtitle" => "DVB",
        "mov_text" => "Texte",
        "webvtt" => "WebVTT",
        var other when other.StartsWith("pcm_") => "PCM",
        var other => other.ToUpperInvariant()
    };

    private static TrackOption Describe(MediaTrack track, int position)
    {
        var details = new List<string> { track.IsDts ? "DTS → AC3" : CodecName(track.Codec) };
        if (track.Kind == "audio" && track.Channels > 0)
            details.Add(track.Channels switch { 1 => "mono", 2 => "stéréo", 6 => "5.1", 8 => "7.1", var count => $"{count} canaux" });
        if (track.IsForced) details.Add("forcés");
        if (string.IsNullOrWhiteSpace(track.Title)) details.Add($"piste {position}");
        else if (!details.Contains(track.Title.Trim(), StringComparer.OrdinalIgnoreCase)) details.Add(track.Title.Trim());
        return new TrackOption(track, LanguageName(track.Language), string.Join(" · ", details));
    }

    private static string Describe(MediaInfo info)
    {
        var details = new List<string>();
        if (info.Duration > 0) details.Add(FormatDuration(info.Duration));
        try { details.Add(FormatSize(new FileInfo(info.Path).Length)); }
        catch (IOException) { }
        details.Add(Count(info.Audio.Count, "piste audio", "pistes audio"));
        details.Add(info.Subtitles.Count == 0 ? "sans sous-titres" : Count(info.Subtitles.Count, "sous-titre", "sous-titres"));
        return string.Join(" · ", details);
    }

    private static string Count(int count, string singular, string plural) =>
        $"{count} {(count > 1 ? plural : singular)}";

    private static string FormatDuration(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Round(seconds));
        if (time.TotalHours >= 1) return $"{(int)time.TotalHours} h {time.Minutes:00}";
        if (time.TotalMinutes >= 1) return $"{(int)time.TotalMinutes} min";
        return $"{time.Seconds} s";
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.0} Go";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0} Mo";
        return $"{Math.Max(1, bytes / 1024)} Ko";
    }

    #endregion
}
