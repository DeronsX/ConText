using System.Drawing;

namespace ConText.Core;

public enum MenuPosition { Caret, Center, Mouse }

public static class MenuLayout
{
    // All coordinates are physical pixels. A monitor can be left of or above the primary.
    public static Rectangle Place(MenuPosition mode, Rectangle area, Point anchor, int width, int height, double scale)
    {
        width=Math.Clamp(width,1,area.Width);
        height=Math.Clamp(height,1,area.Height);
        if (mode==MenuPosition.Center)
            return new(area.Left+(area.Width-width)/2,area.Top+(area.Height-height)/2,width,height);
        int margin=(int)Math.Ceiling((mode==MenuPosition.Mouse ? 16 : 6)*scale);
        int x=anchor.X+(mode==MenuPosition.Mouse ? margin : 0);
        int y=anchor.Y+margin;
        if (y+height>area.Bottom) y=anchor.Y-height-(int)Math.Ceiling(20*scale);
        if (mode==MenuPosition.Mouse && x+width>area.Right) x=anchor.X-width-margin;
        return new(Math.Clamp(x,area.Left,area.Right-width),Math.Clamp(y,area.Top,area.Bottom-height),width,height);
    }
}
