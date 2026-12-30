using System.Drawing;
using System.Runtime.InteropServices;
using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class GalleryTests
{
    const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204;

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    static void Click(Gallery gallery, Point p, int message = WM_LBUTTONDOWN) =>
        SendMessage(gallery.Handle, message, 1, (p.Y << 16) | p.X);

    static Point Middle(GalleryItem item) => new(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2);

    [Fact]
    public void Every_click_on_a_crosshair_counts_even_on_the_selected_one() => Ui.Run(() =>
    {
        using var image = new Bitmap(64, 64);
        using var gallery = new Gallery { Size = new(400, 300) };
        GalleryItem dot = new() { Name = "dot", Group = "Pack", Image = image }, circle = new() { Name = "circle", Group = "Pack", Image = image };
        gallery.SetItems([dot, circle]);
        var clicked = new List<string?>();
        gallery.ItemClicked += (s, e) => clicked.Add(gallery.SelectedItem?.Name);

        gallery.Select("dot"); // what selecting a weapon or adding a custom crosshair does
        Assert.Empty(clicked);

        Click(gallery, Middle(dot)); // already highlighted, but the selected weapons may not have it
        Click(gallery, Middle(circle));
        Click(gallery, Middle(circle));
        Assert.Equal(["dot", "circle", "circle"], clicked);

        Click(gallery, new Point(395, 295)); // empty space
        Click(gallery, Middle(dot), WM_RBUTTONDOWN);
        Assert.Equal(3, clicked.Count);
        Assert.Same(circle, gallery.SelectedItem);
    });
}
