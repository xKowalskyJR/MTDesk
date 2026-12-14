using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace MTDesk.Ui;

public partial class RemoteWindow
{
    private const string OptionsFile = "viewer.json";

    // Cerca de 200 ms de som; além disso é atraso, então o que sobra é descartado.
    private const int MaxQueuedSound = 20;

    private StreamOptions _options = StreamOptions.Default;
    private BlockingCollection<byte[]>? _sound;

    private void InitializeOptions()
    {
        // A tela escolhida vale só para esta conexão.
        _options = Storage.Load<ViewerOptions>(OptionsFile).Apply(StreamOptions.Default);

        Choices(QualityList, "quality", _options.Quality, v => _options with { Quality = v },
            (35, "Baixa"), (65, "Média"), (85, "Alta"));
        Choices(ScaleList, "scale", _options.Scale, v => _options with { Scale = v },
            (50, "50%"), (75, "75%"), (100, "Original"));
        Choices(FpsList, "fps", _options.Fps, v => _options with { Fps = v },
            (15, "15"), (30, "30"), (60, "60"));
        Choices(CursorList, "cursor", (byte)(_options.RemoteCursor ? 1 : 0), v => _options with { RemoteCursor = v != 0 },
            (0, "Só o meu cursor"), (1, "Mostrar também o do outro PC"));
        SoundCheck.IsChecked = _options.Audio;
        SoundCheck.Click += (_, _) => Change(_options with { Audio = SoundCheck.IsChecked == true });
        DisconnectButton.Click += (_, _) => Close();

        _connection.ScreensReceived += list => Dispatcher.BeginInvoke(() => ShowScreens(list));
        _connection.SoundReceived += OnSound;
        Tools.ToolTip = "Atualize o MTDesk no outro PC para usar estas opções.";
    }

    // O outro PC só manda a lista de telas se entender as opções.
    private void ShowScreens(string list)
    {
        var screens = list.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        int primary = Math.Max(0, Array.FindIndex(screens, s => s.EndsWith('*')));
        ScreenList.Children.Clear();
        Choices(ScreenList, "screen", (byte)primary, v => _options with { Screen = v },
            screens.Take(StreamOptions.PrimaryScreen).Select((s, i) =>
                ((byte)i, $"Tela {i + 1} ({s.TrimEnd('*')}){(i == primary ? ", principal" : "")}")).ToArray());
        Tools.IsEnabled = true;
        Tools.ToolTip = null;
        Change(_options);
    }

    private void Choices(Panel panel, string group, byte current, Func<byte, StreamOptions> choose,
        params (byte Value, string Text)[] items)
    {
        foreach (var (value, text) in items)
        {
            var button = new RadioButton
            {
                Content = text,
                GroupName = $"{group}{GetHashCode()}",
                Focusable = false,
                IsChecked = value == current,
                Style = (Style)FindResource("Tab"),
            };
            button.Click += (_, _) => Change(choose(value));
            panel.Children.Add(button);
        }
    }

    private void Change(StreamOptions options)
    {
        _options = options;
        _connection.Send(Msg.Options, options.ToBytes());
        if (!options.Audio) StopSound();
        try { Storage.Save(OptionsFile, ViewerOptions.From(options)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write($"não salvei as opções da tela remota: {e.Message}");
        }
    }

    private void OnSound(byte[] chunk)
    {
        if (!_options.Audio) return;
        var queue = _sound;
        if (queue is null)
        {
            queue = _sound = new BlockingCollection<byte[]>();
            new Thread(() =>
            {
                try { Audio.Play(queue); }
                catch (Exception e) when (e is COMException or InvalidCastException)
                {
                    Log.Write($"não consegui tocar o som: {e.Message}");
                }
            })
            { IsBackground = true, Name = "som" }.Start();
        }
        try
        {
            if (queue.Count < MaxQueuedSound) queue.Add(chunk);
        }
        catch (InvalidOperationException) { }
    }

    private void StopSound()
    {
        _sound?.CompleteAdding();
        _sound = null;
    }
}

public sealed class ViewerOptions
{
    public byte Quality { get; set; } = StreamOptions.Default.Quality;
    public byte Fps { get; set; } = StreamOptions.Default.Fps;
    public byte Scale { get; set; } = StreamOptions.Default.Scale;
    public bool RemoteCursor { get; set; } = StreamOptions.Default.RemoteCursor;
    public bool Audio { get; set; }

    public StreamOptions Apply(StreamOptions options) =>
        options with { Quality = Quality, Fps = Fps, Scale = Scale, RemoteCursor = RemoteCursor, Audio = Audio };

    public static ViewerOptions From(StreamOptions o) =>
        new() { Quality = o.Quality, Fps = o.Fps, Scale = o.Scale, RemoteCursor = o.RemoteCursor, Audio = o.Audio };
}
