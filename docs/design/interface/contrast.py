"""WCAG 2.1 contrast ratios for the real DarkTheme.xaml colours. Usage: contrast.py [path/to/DarkTheme.xaml]"""
import re,sys,pathlib
p=sys.argv[1] if len(sys.argv)>1 else str(pathlib.Path(__file__).resolve().parents[3]/"src/BladeControl.UI/Themes/DarkTheme.xaml")
C={k:v[-6:] for k,v in re.findall(r'SolidColorBrush x:Key="(\w+?)Brush" Color="#([0-9A-Fa-f]+)"',open(p,encoding="utf-8-sig").read())}
# (constants that live outside the theme)
C.update(SeriesCpu="3FB950",SeriesGpu="58A6FF",SeriesFan="D9A441",SystemBlack="000000",NewMuted="95A29A",NewControl="6B7A70",NewGoodFill="46D27B")
rgb=lambda h:[int(h[i:i+2],16) for i in(0,2,4)]
def lum(c): 
    l=[(x/255)/12.92 if x/255<=.04045 else ((x/255+.055)/1.055)**2.4 for x in c]; return .2126*l[0]+.7152*l[1]+.0722*l[2]
def ratio(f,b,o=1,under=None):
    """o: group opacity applied to both text and its fill, composited over `under`."""
    f,b=rgb(C[f]),rgb(C[b])
    if o<1:
        u=rgb(C[under]); f=[o*x+(1-o)*y for x,y in zip(f,u)]; b=[o*x+(1-o)*y for x,y in zip(b,u)]
    a,z=sorted((lum(f),lum(b)),reverse=True); return (a+.05)/(z+.05)
R=[("Body text on window","TextPrimary","WindowBackground",4.5),("Body text on card","TextPrimary","Surface",4.5),
("Secondary text on raised (idle segment)","TextSecondary","SurfaceRaised",4.5),("Secondary text on card","TextSecondary","Surface",4.5),
("MUTED captions/eyebrows on window","TextMuted","WindowBackground",4.5),("MUTED captions/eyebrows on card","TextMuted","Surface",4.5),
("MUTED captions on raised (events, options)","TextMuted","SurfaceRaised",4.5),("MUTED captions on selected option","TextMuted","AccentSoft",4.5),
("MUTED caption on warning banner","TextMuted","WarningBackground",4.5),("MUTED caption on danger banner","TextMuted","DangerBackground",4.5),
("MUTED tone on muted background (pill)","Muted","MutedBackground",4.5),("MUTED chart axis text on chart frame","TextMuted","WindowBackground",4.5),
("Accent text on selected segment","Accent","AccentSoft",4.5),("Primary button text","WindowBackground","Accent",4.5),
("Danger button text","Danger","DangerBackground",4.5),("Warning text on card","Warning","Surface",4.5),("Warning text on warning banner","Warning","WarningBackground",4.5),
("Good text on good banner","Good","GoodBackground",4.5),("Danger text on card","Danger","Surface",4.5),
("Text box/combo/checkbox outline on card","BorderStrong","Surface",3),("Checkbox outline vs own fill","BorderStrong","SurfaceRaised",3),
("Secondary button outline on card","BorderStrong","Surface",3),("Option tile outline on card","Border","Surface",3),
("Slider track fill on card","SurfaceRaised","Surface",3),("Slider travelled part on card","Accent","Surface",3),("Scrollbar thumb on window","BorderStrong","WindowBackground",3),
("Selected segment fill vs card (compact)","AccentSoft","Surface",3),("Accent text vs idle segment text","Accent","TextSecondary",3),
("Default WPF focus dash (black) on card","SystemBlack","Surface",3),("Default WPF focus dash (black) on window","SystemBlack","WindowBackground",3),("Default WPF focus dash (black) on accent button","SystemBlack","Accent",3),
("Focused field border (accent) on card","Accent","Surface",3),
("CPU line on plot","SeriesCpu","ChartPlotBackground",3),("GPU line on plot","SeriesGpu","ChartPlotBackground",3),("Fan line on plot","SeriesFan","ChartPlotBackground",3),
("CPU line vs GPU line","SeriesCpu","SeriesGpu",3),
("PROPOSED muted on window","NewMuted","WindowBackground",4.5),("PROPOSED muted on card","NewMuted","Surface",4.5),("PROPOSED muted on raised","NewMuted","SurfaceRaised",4.5),("PROPOSED muted on selected option","NewMuted","AccentSoft",4.5),("PROPOSED muted on warning banner","NewMuted","WarningBackground",4.5),("PROPOSED muted on hover","NewMuted","SurfaceHover",4.5),
("PROPOSED control outline on card","NewControl","Surface",3),("PROPOSED control outline on raised","NewControl","SurfaceRaised",3),("PROPOSED control outline on window","NewControl","WindowBackground",3),
("PROPOSED focus ring (TextPrimary) on card","TextPrimary","Surface",3),("PROPOSED focus ring on selected","TextPrimary","AccentSoft",3)]
if __name__=="__main__":
    print("| Pair | Colours | Ratio | Needs | Result |\n|---|---|---|---|---|")
    for n,f,b,t in R:
        r=ratio(f,b); print(f"| {n} | #{C[f]} on #{C[b]} | {int(r*100)/100:.2f} | {t} | {'pass' if r>=t else '**fail**'} |")
    print("\nDisabled controls (exempt from 1.4.3, but the user still has to read what is unavailable)")
    for n,f,b,o,u in [("Disabled primary button .38","WindowBackground","Accent",.38,"Surface"),("Disabled secondary button .38","TextPrimary","SurfaceRaised",.38,"Surface"),("Custom card .55, option .42","TextPrimary","SurfaceRaised",.55*.42,"Surface"),("Custom card .55 caption","TextMuted","Surface",.55,"WindowBackground")]:
        print(f"| {n} | {ratio(f,b,o,u):.2f} |")
