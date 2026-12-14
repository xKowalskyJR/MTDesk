using System.Net;

namespace MTDesk.Host;

public sealed class SessionNotice : Form
{
    public SessionNotice(IPAddress address, Action disconnect)
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(180, 40, 40);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.Manual;

        var panel = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(8), WrapContents = false };
        panel.Controls.Add(new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Text = $"● Este PC está sendo controlado por {address}",
        });
        var button = new Button { AutoSize = true, Text = "Desconectar", ForeColor = Color.Black, BackColor = Color.White };
        button.Click += (_, _) => disconnect();
        panel.Controls.Add(button);
        Controls.Add(panel);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x00000080;
            return p;
        }
    }
}
