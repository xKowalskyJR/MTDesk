// Janela preta da tela de privacidade. É um programa separado porque só um executável pequeno,
// assinado e com uiAccess consegue ficar por cima do menu Iniciar e das notificações.
// Compilado junto com o MTDesk pelo compilador do .NET Framework (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class Cover : Form
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

    public Cover(Rectangle bounds)
    {
        Text = "MTDeskTela";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Bounds = bounds;
        Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Acesso remoto em andamento",
            ForeColor = Color.DimGray,
            Font = new Font("Segoe UI", 18),
            TextAlign = ContentAlignment.MiddleCenter,
        });
    }

    // Os cliques atravessam a janela, e ela não rouba o foco.
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            p.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8;
            return p;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetLayeredWindowAttributes(Handle, 0, 255, 2);
        // Fora da captura: quem controla à distância continua vendo a área de trabalho.
        if (!SetWindowDisplayAffinity(Handle, 0x11)) Environment.Exit(3);
    }

    public void Raise()
    {
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
    }
}

static class Program
{
    const int SilenceLimit = 20000;

    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    static readonly List<Cover> Covers = new List<Cover>();

    // MTDeskTela.exe <processo do MTDesk> <evento de pronto> <evento de sinal de vida>
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 3) return;
        SetProcessDpiAwarenessContext(new IntPtr(-4));

        Process parent;
        EventWaitHandle ready, alive;
        try
        {
            parent = Process.GetProcessById(int.Parse(args[0]));
            ready = EventWaitHandle.OpenExisting(args[1]);
            alive = EventWaitHandle.OpenExisting(args[2]);
        }
        catch (ArgumentException) { return; } // o MTDesk fechou antes de a janela abrir
        catch (WaitHandleCannotBeOpenedException) { return; }

        // A tela preta só existe enquanto o MTDesk existir e continuar recebendo o outro lado.
        new Thread(() => { parent.WaitForExit(); Environment.Exit(0); }) { IsBackground = true }.Start();
        new Thread(() =>
        {
            while (alive.WaitOne(SilenceLimit)) { }
            Environment.Exit(0);
        }) { IsBackground = true }.Start();

        Build();
        SystemEvents.DisplaySettingsChanged += delegate { Build(); };

        var top = new System.Windows.Forms.Timer { Interval = 100 };
        top.Tick += delegate { foreach (Cover cover in Covers) cover.Raise(); };
        top.Start();
        ready.Set();
        Application.Run();
    }

    // Uma janela por monitor; refeitas quando os monitores mudam.
    static void Build()
    {
        var old = new List<Cover>(Covers);
        Covers.Clear();
        foreach (Screen screen in Screen.AllScreens) Covers.Add(new Cover(screen.Bounds));
        foreach (Cover cover in Covers) cover.Show();
        foreach (Cover cover in old) cover.Close();
    }
}
