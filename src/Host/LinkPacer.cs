using System.Diagnostics;

namespace MTDesk.Host;

// Ajusta o vídeo ao que a rede aguenta: quando a confirmação dos quadros demora, comprime mais e
// deixa menos quadros a caminho, para a imagem não ficar atrasada em relação ao mouse.
public sealed class LinkPacer
{
    public const int FramesInFlight = 4;
    private const int Normal = 3;
    private const int Slack = 90, Limit = 350, MinQuality = 25;

    private readonly object _sync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<long> _sent = new();
    private long _best = long.MaxValue, _bestSince, _lastCut;
    private int _cut;
    private volatile bool _game, _video;

    // Em jogo a imagem precisa chegar logo: menos quadros a caminho e menos tolerância ao atraso.
    public bool Game { set => _game = value; }

    // O vídeo H.264 não tem como reduzir quadro a quadro: com poucos quadros a caminho o fps cai pelo tempo de ida e volta,
    // não pela banda. Por isso ele ganha uma janela maior e só encolhe de verdade com a rede engasgada.
    public bool Video { set => _video = value; }

    public int Window
    {
        get
        {
            lock (_sync)
            {
                if (_video) return _cut >= 48 ? 2 : FramesInFlight;
                return _cut >= 36 ? 1 : _cut > 0 || _game ? 2 : Normal;
            }
        }
    }

    public int Cut
    {
        get { lock (_sync) return _cut; }
    }

    public int InFlight
    {
        get { lock (_sync) return _sent.Count; }
    }

    // A qualidade escolhida por quem controla é o teto.
    public byte Quality(byte chosen)
    {
        lock (_sync) return (byte)Math.Max(Math.Min((int)chosen, MinQuality), chosen - _cut);
    }

    public void Sent()
    {
        lock (_sync) _sent.Enqueue(_clock.ElapsedMilliseconds);
    }

    public void Acked()
    {
        lock (_sync)
        {
            if (!_sent.TryDequeue(out long sent)) return;
            long now = _clock.ElapsedMilliseconds, delay = now - sent;
            // A menor demora recente é a da rede livre; ela é medida de novo de tempos em tempos.
            if (delay <= _best || now - _bestSince > 20_000) (_best, _bestSince) = (delay, now);

            if (delay > Math.Min(_best + (_game ? Slack / 3 : Slack), Limit))
            {
                if (now - _lastCut < 200) return;
                _cut = Math.Min(_cut + 12, 60);
                _lastCut = now;
            }
            else if (delay < _best + (_game ? Slack / 6 : Slack / 2)) _cut = Math.Max(0, _cut - 2);
        }
    }
}
