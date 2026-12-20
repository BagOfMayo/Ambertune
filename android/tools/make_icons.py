"""Makes the app's logo drawables from docs/logo/ambertune-icon.svg (the desktop app's logo).

Run it again whenever the logo changes:  python -I android/tools/make_icons.py

Writes, into app/src/main/res/drawable/:
- ic_launcher_foreground.xml: the amber and note, centred in the 108 dp adaptive-icon canvas and kept inside its
  66 dp safe zone, so no launcher's mask (circle, squircle, rounded square) cuts them. The gold tile is the icon's
  background colour (values/colors.xml: ic_launcher_background).
- ic_launcher_monochrome.xml: the amber's outline and the note in one colour, for Android 13+ themed icons.
- ic_logo.xml: the whole logo (gold tile included), for the app's own screens.
"""
import os
import re
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..'))
SVG = os.path.join(ROOT, 'docs', 'logo', 'ambertune-icon.svg')
OUT = os.path.join(ROOT, 'android', 'app', 'src', 'main', 'res', 'drawable')

NS = {'s': 'http://www.w3.org/2000/svg'}
svg = ET.parse(SVG).getroot()
paths = svg.findall('s:path', NS)
amber, shine = paths[0], paths[1]
note_group = svg.find('s:g', NS)
note_path = note_group.find('s:path', NS)
note_ellipse = note_group.find('s:ellipse', NS)
tile = svg.find('s:rect', NS)
stops = svg.findall('.//s:stop', NS)

amber_d = amber.get('d')
shine_d = shine.get('d')
note_d = note_path.get('d')
note_dx, note_dy = (float(v) for v in re.search(r'translate\((-?[\d.]+) (-?[\d.]+)\)', note_group.get('transform')).groups())
cx, cy = float(note_ellipse.get('cx')), float(note_ellipse.get('cy'))
rx, ry = float(note_ellipse.get('rx')), float(note_ellipse.get('ry'))
rotation = float(re.search(r'rotate\((-?[\d.]+)', note_ellipse.get('transform')).group(1))
ellipse_d = f'M{cx - rx:g},{cy:g} a{rx:g},{ry:g} 0 1,0 {2 * rx:g},0 a{rx:g},{ry:g} 0 1,0 {-2 * rx:g},0 Z'

# The gradient is given in the amber's bounding box (objectBoundingBox): turn it into the drawing's own units.
numbers = [float(n) for n in re.findall(r'-?\d+(?:\.\d+)?', amber_d)]
xs, ys = numbers[0::2], numbers[1::2]
left, right, top, bottom = min(xs), max(xs), min(ys), max(ys)
grad = svg.find('.//s:linearGradient', NS)
gx1, gy1 = left + float(grad.get('x1')) * (right - left), top + float(grad.get('y1')) * (bottom - top)
gx2, gy2 = left + float(grad.get('x2')) * (right - left), top + float(grad.get('y2')) * (bottom - top)
gradient_items = '\n'.join(
    f'                    <item android:offset="{s.get("offset")}" android:color="#FF{s.get("stop-color")[1:].upper()}" />'
    for s in stops)

rim = amber.get('stroke').upper()
rim_width = amber.get('stroke-width')
shine_color = shine.get('stroke').upper()
shine_width = shine.get('stroke-width')
note_color = note_path.get('fill').upper()
tile_color = tile.get('fill').upper()
tile_r = float(tile.get('rx'))

HEADER = '''<?xml version="1.0" encoding="utf-8"?>
<!-- Made by android/tools/make_icons.py from docs/logo/ambertune-icon.svg: change the logo there and run the script. -->
'''


def amber_and_note(indent, monochrome=False):
    pad = ' ' * indent
    if monochrome:
        amber_xml = f'''{pad}<path
{pad}    android:pathData="{amber_d}"
{pad}    android:strokeColor="#FFFFFFFF"
{pad}    android:strokeWidth="6" />'''
        shine_xml = ''
        color = '#FFFFFFFF'
    else:
        # The fill and the rim are two paths: when one path has a gradient fill and a plain-colour stroke, Android
        # draws the stroke with the fill's gradient (the rim vanished in the launcher icon).
        amber_xml = f'''{pad}<path
{pad}    android:pathData="{amber_d}">
{pad}    <aapt:attr name="android:fillColor">
{pad}        <gradient
{pad}            android:type="linear"
{pad}            android:startX="{gx1:.2f}"
{pad}            android:startY="{gy1:.2f}"
{pad}            android:endX="{gx2:.2f}"
{pad}            android:endY="{gy2:.2f}">
{gradient_items.replace('                    ', pad + '            ')}
{pad}        </gradient>
{pad}    </aapt:attr>
{pad}</path>
{pad}<path
{pad}    android:pathData="{amber_d}"
{pad}    android:strokeColor="#FF{rim[1:]}"
{pad}    android:strokeWidth="{rim_width}" />'''
        shine_xml = f'''
{pad}<path
{pad}    android:pathData="{shine_d}"
{pad}    android:strokeColor="#FF{shine_color[1:]}"
{pad}    android:strokeWidth="{shine_width}"
{pad}    android:strokeLineCap="round" />'''
        color = f'#FF{note_color[1:]}'
    return f'''{amber_xml}{shine_xml}
{pad}<group android:translateX="{note_dx:g}" android:translateY="{note_dy:g}">
{pad}    <path
{pad}        android:pathData="{note_d}"
{pad}        android:fillColor="{color}" />
{pad}    <group
{pad}        android:pivotX="{cx:g}"
{pad}        android:pivotY="{cy:g}"
{pad}        android:rotation="{rotation:g}">
{pad}        <path
{pad}            android:pathData="{ellipse_d}"
{pad}            android:fillColor="{color}" />
{pad}    </group>
{pad}</group>'''


# The logo is 120 units square and the amber's middle is at (60, 60). In the 108-unit adaptive-icon canvas the safe
# zone is a circle of radius 33 around (54, 54); the amber reaches about 56 units from its middle (rim included), so
# up to 0.58 stays inside. 0.52 leaves a gold margin all round, also in a launcher's round mask.
SCALE = 0.52
ADAPTIVE_GROUP = (f'android:pivotX="60" android:pivotY="60" android:scaleX="{SCALE}" android:scaleY="{SCALE}" '
                  'android:translateX="-6" android:translateY="-6"')


def adaptive(name, monochrome):
    body = amber_and_note(8, monochrome)
    aapt = '' if monochrome else '\n    xmlns:aapt="http://schemas.android.com/aapt"'
    xml = f'''{HEADER}<vector xmlns:android="http://schemas.android.com/apk/res/android"{aapt}
    android:width="108dp"
    android:height="108dp"
    android:viewportWidth="108"
    android:viewportHeight="108">
    <group {ADAPTIVE_GROUP.replace(' android:', chr(10) + '        android:')}>
{body}
    </group>
</vector>
'''
    open(os.path.join(OUT, name), 'w', encoding='utf-8', newline='\n').write(xml)


def logo():
    r = tile_r
    tile_d = (f'M{r:g},0 H{120 - r:g} A{r:g},{r:g} 0 0 1 120,{r:g} V{120 - r:g} A{r:g},{r:g} 0 0 1 {120 - r:g},120 '
              f'H{r:g} A{r:g},{r:g} 0 0 1 0,{120 - r:g} V{r:g} A{r:g},{r:g} 0 0 1 {r:g},0 Z')
    xml = f'''{HEADER}<vector xmlns:android="http://schemas.android.com/apk/res/android"
    xmlns:aapt="http://schemas.android.com/aapt"
    android:width="120dp"
    android:height="120dp"
    android:viewportWidth="120"
    android:viewportHeight="120">
    <path
        android:pathData="{tile_d}"
        android:fillColor="#FF{tile_color[1:]}" />
{amber_and_note(4)}
</vector>
'''
    open(os.path.join(OUT, 'ic_logo.xml'), 'w', encoding='utf-8', newline='\n').write(xml)


os.makedirs(OUT, exist_ok=True)
adaptive('ic_launcher_foreground.xml', monochrome=False)
adaptive('ic_launcher_monochrome.xml', monochrome=True)
logo()
print('tile colour (values/colors.xml ic_launcher_background):', tile_color)
print('wrote', sorted(f for f in os.listdir(OUT) if f.startswith('ic_')))
