namespace OneEar;

/// <summary>A tiny, nearly invisible window that hides the PC's pointer while the Mac is being controlled.</summary>
internal sealed class CursorCover : Form
{
    private const int NoActivateStyle = 0x08000000;
    private const int ToolWindowStyle = 0x00000080;
    private const int CoverSize = 40;

    public CursorCover()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0.01;
        Size = new Size(CoverSize, CoverSize);

        using var emptyImage = new Bitmap(32, 32);
        Cursor = new Cursor(emptyImage.GetHicon());
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= NoActivateStyle | ToolWindowStyle;
            return parameters;
        }
    }

    public void ShowAround(Point center)
    {
        Location = new Point(center.X - CoverSize / 2, center.Y - CoverSize / 2);
        Show();
    }
}
