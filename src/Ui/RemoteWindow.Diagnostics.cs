using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MTDesk.Client;

namespace MTDesk.Ui;

// Menu "Diagnóstico": números da conexão em tempo real, no menu e numa sobreposição sobre a tela.
public partial class RemoteWindow
{
    private const int History = 60;
    private const double GraphWidth = 300, GraphHeight = 50;

    private readonly List<double> _latency = new();
    private readonly Dictionary<string, TextBlock> _diagValues = new();
    private readonly Stopwatch _diagClock = Stopwatch.StartNew();
    private DispatcherTimer? _diagTimer;
    private long _frames, _frameBytes, _decodeTicks;
    private long _lastReceived, _lastSent;
    private double _fps, _decodeMs, _frameKb, _receiveMbps, _sendMbps;

    private static readonly string[] DiagRows =
    [
        "Latência", "Variação (jitter)", "Mínima e máxima", "Quadros por segundo", "Taxa recebida", "Taxa enviada",
        "Tamanho médio do quadro", "Decodificação", "Decodificador", "Transporte do vídeo", "Resolução remota", "Ajuste escolhido", "Segurança",
        "Endereço remoto", "Tempo conectado", "Total recebido", "Total enviado",
    ];

    private void InitializeDiagnostics()
    {
        OverlayCheck.IsChecked = _saved.Overlay;
        OverlayCheck.Click += (_, _) =>
        {
            _saved.Overlay = OverlayCheck.IsChecked == true;
            SaveOptions();
            UpdateDiagnostics();
        };
        OverlayInlineCheck.IsChecked = _saved.OverlayInline;
        OverlayInlineCheck.Click += (_, _) =>
        {
            _saved.OverlayInline = OverlayInlineCheck.IsChecked == true;
            SaveOptions();
            UpdateDiagnostics();
        };
        DiagTab.Checked += (_, _) => UpdateDiagnostics();
        foreach (var name in DiagRows)
        {
            var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190 };
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text = Loc.T(name), Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 16, 0) });
            DiagList.Children.Add(row);
            _diagValues[name] = value;
        }
        Overlay.Visibility = _saved.Overlay ? Visibility.Visible : Visibility.Collapsed;
        Closed += (_, _) => _diagTimer?.Stop();
    }

    private void ListenDiagnostics(RemoteConnection connection)
    {
        connection.LatencyMeasured += ms => Dispatcher.BeginInvoke(() =>
        {
            _latency.Add(ms);
            if (_latency.Count > History) _latency.RemoveAt(0);
        });
        _diagClock.Restart();
        _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _diagTimer.Tick += (_, _) => TickDiagnostics();
        _diagTimer.Start();
    }

    // Chamado a cada quadro recebido, de qualquer thread.
    private void CountFrame(int bytes, long decodeTicks)
    {
        Interlocked.Increment(ref _frames);
        Interlocked.Add(ref _frameBytes, bytes);
        Interlocked.Add(ref _decodeTicks, decodeTicks);
    }

    private void TickDiagnostics()
    {
        if (_connection is not { } connection) return;
        double seconds = Math.Max(0.1, _diagClock.Elapsed.TotalSeconds);
        _diagClock.Restart();

        long frames = Interlocked.Exchange(ref _frames, 0);
        long bytes = Interlocked.Exchange(ref _frameBytes, 0);
        long ticks = Interlocked.Exchange(ref _decodeTicks, 0);
        _fps = frames / seconds;
        _frameKb = frames == 0 ? 0 : bytes / (double)frames / 1024;
        _decodeMs = frames == 0 ? 0 : ticks * 1000.0 / Stopwatch.Frequency / frames;

        long received = connection.BytesReceived, sent = connection.BytesSent;
        _receiveMbps = (received - _lastReceived) * 8 / seconds / 1e6;
        _sendMbps = (sent - _lastSent) * 8 / seconds / 1e6;
        (_lastReceived, _lastSent) = (received, sent);

        UpdateDiagnostics();
    }

    private void UpdateDiagnostics()
    {
        Overlay.Visibility = _saved.Overlay ? Visibility.Visible : Visibility.Collapsed;
        if (_saved.Overlay) UpdateOverlay();
        if (DiagTab.IsChecked == true) UpdateMenu();
    }

    private static Brush Good => Brushes.LimeGreen;
    private static Brush Medium => Brushes.Gold;
    private static Brush Bad => Brushes.IndianRed;

    private double LastLatency => _latency.Count == 0 ? double.NaN : _latency[^1];

    private static Brush LatencyColor(double ms) => double.IsNaN(ms) ? Brushes.Gray : ms < 40 ? Good : ms < 100 ? Medium : Bad;

    // A tela só manda quadros quando algo muda; com a tela quase parada, poucos quadros é normal e não deve alarmar.
    // Sem limite, a meta é a da tela: 60 quadros.
    private int FpsGoal => _options.Fps == StreamOptions.UnlimitedFps ? 60 : _options.Fps;
    private string FpsText => _options.Fps == StreamOptions.UnlimitedFps ? Loc.T("ilimitado") : _options.Fps.ToString();

    private Brush FpsColor() => _receiveMbps < 2 ? Good : _fps >= FpsGoal * 0.85 ? Good : _fps >= FpsGoal * 0.5 ? Medium : Bad;

    private void UpdateOverlay()
    {
        var text = OverlayText.Inlines;
        text.Clear();
        void Line(string label, string value, Brush color, bool last = false)
        {
            text.Add(new Run(label.PadRight(4)) { Foreground = Brushes.Gray });
            text.Add(new Run(value) { Foreground = color, FontWeight = FontWeights.SemiBold });
            if (!last) text.Add(_saved.OverlayInline ? new Run("    ") : new LineBreak());
        }
        double latency = LastLatency;
        Line("LAT", double.IsNaN(latency) ? "-" : $"{latency:F0} ms", LatencyColor(latency));
        Line("FPS", $"{_fps:F0}", FpsColor());
        Line("RX", $"{_receiveMbps:F1} Mbps", Brushes.White);
        Line("DEC", $"{_decodeMs:F1} ms", Brushes.White, last: _canvas is null);
        if (_canvas is not null) Line("RES", $"{_canvas.PixelWidth}x{_canvas.PixelHeight}", Brushes.White, last: true);
    }

    private void UpdateMenu()
    {
        var connection = _connection;
        double latency = LastLatency;
        void Set(string name, string value, Brush? color = null)
        {
            _diagValues[name].Text = value;
            _diagValues[name].Foreground = color ?? (Brush)FindResource("Text");
        }

        Set("Latência", double.IsNaN(latency) ? "-" : $"{latency:F0} ms", LatencyColor(latency));
        if (_latency.Count > 1)
        {
            double jitter = _latency.Zip(_latency.Skip(1), (a, b) => Math.Abs(b - a)).Average();
            Set("Variação (jitter)", $"{jitter:F1} ms", jitter < 10 ? Good : jitter < 30 ? Medium : Bad);
            Set("Mínima e máxima", $"{_latency.Min():F0} / {_latency.Max():F0} ms");
        }
        else
        {
            Set("Variação (jitter)", "-");
            Set("Mínima e máxima", "-");
        }
        Set("Quadros por segundo", $"{_fps:F0} / {FpsText}", FpsColor());
        Set("Taxa recebida", $"{_receiveMbps:F2} Mbps");
        Set("Taxa enviada", $"{_sendMbps:F2} Mbps");
        Set("Tamanho médio do quadro", $"{_frameKb:F0} KB");
        Set("Decodificação", $"{_decodeMs:F1} ms");
        Set("Decodificador", _videoOn ? _decoder?.Report() ?? "-" : "-");
        Set("Transporte do vídeo", _videoOn ? connection?.VideoTransport ?? "-" : "-");
        Set("Resolução remota", _canvas is null ? "-" : $"{_canvas.PixelWidth} x {_canvas.PixelHeight}");
        Set("Ajuste escolhido", $"{(_options.Quality == StreamOptions.Automatic ? Loc.T("Automática") : _options.Quality + "%")} · {_options.Scale}% · {FpsText} fps");
        Set("Segurança", connection?.Security ?? "-");
        Set("Endereço remoto", connection?.RemoteEndpoint ?? "-");
        Set("Tempo conectado", connection is null ? "-" : connection.Elapsed.ToString(@"hh\:mm\:ss"));
        Set("Total recebido", connection is null ? "-" : Size(connection.BytesReceived));
        Set("Total enviado", connection is null ? "-" : Size(connection.BytesSent));
        DrawGraph();
    }

    // Últimos 60 segundos de latência.
    private void DrawGraph()
    {
        var points = new PointCollection();
        if (_latency.Count > 1)
        {
            double top = Math.Max(100, _latency.Max() * 1.1);
            for (int i = 0; i < _latency.Count; i++)
                points.Add(new Point(i * GraphWidth / (History - 1), GraphHeight - 2 - Math.Min(_latency[i], top) / top * (GraphHeight - 4)));
            LatencyScale.Text = $"{top:F0} ms";
        }
        LatencyLine.Points = points;
    }
}
