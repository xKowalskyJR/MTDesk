// Janela preta da tela de privacidade. É um programa separado porque só um executável pequeno,
// assinado e com uiAccess consegue ficar por cima do menu Iniciar e das notificações.
// Compilado junto com o MTDesk pelo compilador do .NET Framework (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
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

// Pede a senha de conexão a quem está diante do computador. Fica fora da captura: quem controla não a vê.
class Prompt : Form
{
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    readonly string pipe;
    readonly TextBox box = new TextBox();
    readonly Label message = new Label();
    readonly Button ok = new Button();
    readonly System.Windows.Forms.Timer idle = new System.Windows.Forms.Timer();

    public Prompt(string pipe, Rectangle area)
    {
        this.pipe = pipe;
        Text = "MTDesk";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(24, 25, 29);
        ForeColor = Color.FromArgb(232, 234, 240);
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(400, 170);
        StartPosition = FormStartPosition.Manual;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);

        Controls.Add(new Label
        {
            Left = 20, Top = 16, Width = 360, Height = 44,
            Text = "Este computador está sendo controlado. Digite a senha de conexão para desativar a tela preta.",
        });
        box.Left = 20; box.Top = 68; box.Width = 360;
        box.UseSystemPasswordChar = true;
        box.BackColor = Color.FromArgb(37, 39, 45);
        box.ForeColor = Color.White;
        box.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(box);

        message.Left = 20; message.Top = 98; message.Width = 360; message.Height = 22;
        message.ForeColor = Color.FromArgb(255, 120, 110);
        Controls.Add(message);

        ok.Text = "Desativar";
        ok.Left = 20; ok.Top = 126; ok.Width = 180; ok.Height = 32;
        ok.FlatStyle = FlatStyle.Flat;
        ok.BackColor = Color.FromArgb(139, 92, 246);
        ok.ForeColor = Color.White;
        ok.FlatAppearance.BorderSize = 0;
        ok.Click += delegate { Submit(); };
        Controls.Add(ok);

        Button cancel = new Button();
        cancel.Text = "Cancelar";
        cancel.Left = 210; cancel.Top = 126; cancel.Width = 170; cancel.Height = 32;
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.BackColor = Color.FromArgb(44, 47, 54);
        cancel.ForeColor = Color.White;
        cancel.FlatAppearance.BorderSize = 0;
        cancel.Click += delegate { Hide(); };
        Controls.Add(cancel);

        AcceptButton = ok;
        CancelButton = cancel;

        // Sem uso, a janela some e a tela preta volta a ficar inteira.
        idle.Interval = 30000;
        idle.Tick += delegate { Hide(); };
        box.TextChanged += delegate { idle.Stop(); idle.Start(); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, 0x11);
    }

    public void Ask()
    {
        box.Text = "";
        message.Text = "";
        ok.Enabled = true;
        // No monitor em que a pessoa está mexendo.
        Rectangle area = Screen.FromPoint(Cursor.Position).Bounds;
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        if (!Visible) Show();
        Raise();
        // O Windows só entrega o foco a quem estiver ligado à entrada da janela em primeiro plano.
        uint other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), mine = GetCurrentThreadId();
        bool attached = other != 0 && other != mine && AttachThreadInput(mine, other, true);
        Activate();
        SetForegroundWindow(Handle);
        if (attached) AttachThreadInput(mine, other, false);
        box.Focus();
        idle.Stop();
        idle.Start();
    }

    public void Raise()
    {
        if (Visible) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10);
    }

    void Submit()
    {
        if (box.Text.Length == 0) return;
        ok.Enabled = false;
        string typed = box.Text;
        box.Text = "";
        int answer = 3;
        try
        {
            using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                client.Connect(3000);
                byte[] data = Encoding.UTF8.GetBytes(typed);
                if (data.Length > 0 && data.Length <= 256)
                {
                    client.Write(new byte[] { (byte)(data.Length & 255), (byte)(data.Length >> 8) }, 0, 2);
                    client.Write(data, 0, data.Length);
                    client.Flush();
                    answer = client.ReadByte();
                }
            }
        }
        catch (IOException) { }
        catch (TimeoutException) { }
        // Resposta certa: o MTDesk encerra esta janela sozinho.
        if (answer == 0) message.Text = "Senha incorreta.";
        else if (answer == 2) message.Text = "Muitas tentativas. Aguarde um minuto.";
        else if (answer != 1 && answer != -1) message.Text = "Não foi possível conferir a senha.";
        else if (answer == -1) { }
        ok.Enabled = true;
        box.Focus();
    }
}

static class Program
{
    const int SilenceLimit = 20000;

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    static Prompt prompt;
    static string pipeName;
    static Control marshal;
    static HookProc keyboardProc = KeyboardHook, mouseProc = MouseHook;

    // Entrada física (não a injetada por quem controla) abre o pedido de senha.
    static IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam.ToInt32() == 0x100 || wParam.ToInt32() == 0x104))
        {
            int flags = Marshal.ReadInt32(lParam, 8);
            if ((flags & 0x12) == 0) Wake();
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        int message = wParam.ToInt32();
        if (code >= 0 && (message == 0x201 || message == 0x204 || message == 0x207))
        {
            int flags = Marshal.ReadInt32(lParam, 12);
            if ((flags & 3) == 0) Wake();
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static void Wake()
    {
        if (marshal == null || prompt == null) return;
        if (prompt.Visible) return;
        marshal.BeginInvoke(new MethodInvoker(delegate { if (!prompt.Visible) prompt.Ask(); }));
    }

    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    static readonly List<Cover> Covers = new List<Cover>();

    // MTDeskTela.exe <processo do MTDesk> <evento de pronto> <evento de sinal de vida> <canal da senha>
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length != 4) return;
        pipeName = args[3];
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

        marshal = new Form { ShowInTaskbar = false, Opacity = 0, FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1) };
        marshal.CreateControl();
        IntPtr handle = marshal.Handle;
        prompt = new Prompt(pipeName, Screen.PrimaryScreen.Bounds);
        IntPtr module = GetModuleHandle(null);
        SetWindowsHookEx(13, keyboardProc, module, 0);
        SetWindowsHookEx(14, mouseProc, module, 0);

        var top = new System.Windows.Forms.Timer { Interval = 100 };
        top.Tick += delegate
        {
            foreach (Cover cover in Covers) cover.Raise();
            prompt.Raise();
        };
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
