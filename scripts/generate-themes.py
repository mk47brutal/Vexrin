# Regenerate with: python scripts/generate-themes.py
# Generates src/DownloadManager.App/Themes/*.xaml. Every theme must define exactly the same keys.
import os, sys
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'DownloadManager.App', 'Themes')
BRUSHES = ['BackgroundBrush','SidebarBrush','SurfaceBrush','SurfaceAltBrush','SurfaceHoverBrush','SurfacePressedBrush',
 'BorderBrush','BorderStrongBrush','TextBrush','TextSecondaryBrush','MutedBrush','DisabledBrush',
 'AccentBrush','AccentHoverBrush','AccentPressedBrush','AccentSoftBrush','AccentTextBrush',
 'OkBrush','WarnBrush','BadBrush','InfoBrush','SelectionBrush','SelectionTextBrush',
 'InputBrush','InputBorderBrush','InputFocusBrush','ProgressTrackBrush','ProgressFillBrush','ProgressBorderBrush',
 'ToolbarBrush','ToolbarBorderBrush','CardBrush','CardBorderBrush','IconBrush','IconMutedBrush',
 'PopupBrush','ScrollThumbBrush','ScrollThumbHoverBrush','NavSelectedBrush','NavSelectedTextBrush',
 'GridLineBrush','RowAltBrush','HeaderBrush','HeaderTextBrush','HeaderBorderBrush']
SHAPES = ['ControlRadius','CardRadius','SmallRadius','PopupRadius','ProgressRadius','ProgressHeight',
 'ProgressBorderThickness','ListGridLines','NavIndicatorVisibility','DataFont','HeaderFont']
UI = 'pack://application:,,,/Assets/Fonts/#Inter, Segoe UI Variable Text, Segoe UI'
MONO = 'Cascadia Mono, Consolas, Courier New'

T = {}
T['VexrinDark'] = dict(desc='Vexrin Dark (default): charcoal, slightly lighter sidebar, restrained purple.',
 BackgroundBrush='#17161C', SidebarBrush='#1D1B23', SurfaceBrush='#211F28', SurfaceAltBrush='#1B1A21',
 SurfaceHoverBrush='#28252F', SurfacePressedBrush='#302C39', BorderBrush='#2C2933', BorderStrongBrush='#403B4B',
 TextBrush='#ECEAF1', TextSecondaryBrush='#A8A3B4', MutedBrush='#7C778A', DisabledBrush='#56525F',
 AccentBrush='#7558E0', AccentHoverBrush='#8269E8', AccentPressedBrush='#6649CF', AccentSoftBrush='#2B2540', AccentTextBrush='#FFFFFF',
 OkBrush='#5DB985', WarnBrush='#D6A247', BadBrush='#E8705F', InfoBrush='#6EA6E0',
 SelectionBrush='#2B2540', SelectionTextBrush='#F2EFF9', InputBrush='#131217', InputBorderBrush='#2F2C37', InputFocusBrush='#8269E8',
 ProgressTrackBrush='#2E2B36', ProgressFillBrush='#7F62E8', ProgressBorderBrush='#00000000',
 ToolbarBrush='#17161C', ToolbarBorderBrush='#2C2933', CardBrush='#1C1A22', CardBorderBrush='#2A2731',
 IconBrush='#B6B1C2', IconMutedBrush='#6F6A7C', PopupBrush='#24222B', ScrollThumbBrush='#3E3948', ScrollThumbHoverBrush='#565064',
 NavSelectedBrush='#2B2540', NavSelectedTextBrush='#F2EFF9', GridLineBrush='#26242D', RowAltBrush='#00000000',
 HeaderBrush='#00000000', HeaderTextBrush='#7C778A', HeaderBorderBrush='#2C2933',
 ControlRadius='6', CardRadius='8', SmallRadius='4', PopupRadius='8', ProgressRadius='2', ProgressHeight='4',
 ProgressBorderThickness='0', ListGridLines='Horizontal', NavIndicatorVisibility='Visible', DataFont=UI, HeaderFont=UI)

T['VexrinLight'] = dict(desc='Vexrin Light: off-white window, white surfaces, dark text, purple accent.',
 BackgroundBrush='#F4F4F6', SidebarBrush='#EBEBEF', SurfaceBrush='#FFFFFF', SurfaceAltBrush='#F8F8FA',
 SurfaceHoverBrush='#EEEDF3', SurfacePressedBrush='#E3E1EB', BorderBrush='#E0DFE6', BorderStrongBrush='#C7C5D1',
 TextBrush='#1B1A21', TextSecondaryBrush='#56545F', MutedBrush='#83818D', DisabledBrush='#B5B3BD',
 AccentBrush='#6644D6', AccentHoverBrush='#5937C5', AccentPressedBrush='#4C2DAF', AccentSoftBrush='#EDE8FC', AccentTextBrush='#FFFFFF',
 OkBrush='#2E8653', WarnBrush='#A2660A', BadBrush='#C13F2C', InfoBrush='#2D6BB3',
 SelectionBrush='#E9E3FA', SelectionTextBrush='#1B1A21', InputBrush='#FFFFFF', InputBorderBrush='#D3D1DC', InputFocusBrush='#6644D6',
 ProgressTrackBrush='#E3E1EB', ProgressFillBrush='#6644D6', ProgressBorderBrush='#00000000',
 ToolbarBrush='#F4F4F6', ToolbarBorderBrush='#E0DFE6', CardBrush='#FFFFFF', CardBorderBrush='#E0DFE6',
 IconBrush='#4A4854', IconMutedBrush='#9A98A4', PopupBrush='#FFFFFF', ScrollThumbBrush='#CBC9D4', ScrollThumbHoverBrush='#A9A7B5',
 NavSelectedBrush='#E4DEF8', NavSelectedTextBrush='#1B1A21', GridLineBrush='#EBEAF0', RowAltBrush='#00000000',
 HeaderBrush='#00000000', HeaderTextBrush='#83818D', HeaderBorderBrush='#E0DFE6',
 ControlRadius='6', CardRadius='8', SmallRadius='4', PopupRadius='8', ProgressRadius='2', ProgressHeight='4',
 ProgressBorderThickness='0', ListGridLines='Horizontal', NavIndicatorVisibility='Visible', DataFont=UI, HeaderFont=UI)

# Midnight: near-black, almost no borders, no row lines, deep violet, quieter status colors, thinner progress.
T['Midnight'] = dict(desc='Midnight: cool blue-black, flat borderless surfaces, deep indigo-violet, no row lines or sidebar marker.',
 BackgroundBrush='#08090C', SidebarBrush='#08090C', SurfaceBrush='#11131A', SurfaceAltBrush='#0C0E13',
 SurfaceHoverBrush='#141720', SurfacePressedBrush='#1B1F2A', BorderBrush='#12141B', BorderStrongBrush='#222632',
 TextBrush='#EEF0F6', TextSecondaryBrush='#969BAB', MutedBrush='#636878', DisabledBrush='#3E4250',
 AccentBrush='#5E4CDC', AccentHoverBrush='#6A59E4', AccentPressedBrush='#5040C6', AccentSoftBrush='#16142C', AccentTextBrush='#FFFFFF',
 OkBrush='#4C9A78', WarnBrush='#B98F45', BadBrush='#C45F57', InfoBrush='#5A88C2',
 SelectionBrush='#141629', SelectionTextBrush='#FFFFFF', InputBrush='#0D0F14', InputBorderBrush='#191C25', InputFocusBrush='#6B5BEA',
 ProgressTrackBrush='#181B24', ProgressFillBrush='#8573F2', ProgressBorderBrush='#00000000',
 ToolbarBrush='#08090C', ToolbarBorderBrush='#12141B', CardBrush='#08090C', CardBorderBrush='#08090C',
 IconBrush='#A3A8B8', IconMutedBrush='#4F5464', PopupBrush='#13151D', ScrollThumbBrush='#20232E', ScrollThumbHoverBrush='#323644',
 NavSelectedBrush='#141724', NavSelectedTextBrush='#FFFFFF', GridLineBrush='#00000000', RowAltBrush='#00000000',
 HeaderBrush='#00000000', HeaderTextBrush='#5A5F70', HeaderBorderBrush='#141720',
 ControlRadius='7', CardRadius='10', SmallRadius='5', PopupRadius='10', ProgressRadius='1.5', ProgressHeight='3',
 ProgressBorderThickness='0', ListGridLines='None', NavIndicatorVisibility='Collapsed', DataFont=UI, HeaderFont=UI)

# Classic: neutral grays, strong borders, column header band, all grid lines, alternating rows,
# tall square progress bar in traditional green, solid selection, nearly square corners.
T['Classic'] = dict(desc='Classic: neutral grays, strong borders and grid lines, square controls, traditional progress bars.',
 BackgroundBrush='#E4E5E8', SidebarBrush='#D9DADE', SurfaceBrush='#F3F3F4', SurfaceAltBrush='#ECECEE',
 SurfaceHoverBrush='#DCDDE2', SurfacePressedBrush='#CDCFD5', BorderBrush='#B7BAC1', BorderStrongBrush='#8C9099',
 TextBrush='#18191C', TextSecondaryBrush='#44474E', MutedBrush='#6A6E76', DisabledBrush='#A2A5AC',
 AccentBrush='#5536B0', AccentHoverBrush='#48299F', AccentPressedBrush='#3D228A', AccentSoftBrush='#DCD4F3', AccentTextBrush='#FFFFFF',
 OkBrush='#1F7A3A', WarnBrush='#9A5C00', BadBrush='#B3261E', InfoBrush='#1F5FA8',
 SelectionBrush='#C9D6EC', SelectionTextBrush='#0E0F12', InputBrush='#FFFFFF', InputBorderBrush='#9EA2AA', InputFocusBrush='#3C6FB6',
 ProgressTrackBrush='#FFFFFF', ProgressFillBrush='#3E9A50', ProgressBorderBrush='#9EA2AA',
 ToolbarBrush='#D9DADE', ToolbarBorderBrush='#B7BAC1', CardBrush='#FFFFFF', CardBorderBrush='#9EA2AA',
 IconBrush='#3C3F46', IconMutedBrush='#7C8088', PopupBrush='#FBFBFC', ScrollThumbBrush='#B4B7BE', ScrollThumbHoverBrush='#8F939B',
 NavSelectedBrush='#C9D6EC', NavSelectedTextBrush='#0E0F12', GridLineBrush='#DADCE0', RowAltBrush='#F6F6F7',
 HeaderBrush='#E9EAED', HeaderTextBrush='#3C3F46', HeaderBorderBrush='#9EA2AA',
 ControlRadius='2', CardRadius='2', SmallRadius='1', PopupRadius='2', ProgressRadius='0', ProgressHeight='9',
 ProgressBorderThickness='1', ListGridLines='All', NavIndicatorVisibility='Collapsed', DataFont=UI, HeaderFont=UI)

# Terminal: near-black with a green tint kept out of the text, amber accent, monospace for data columns and headers only,
# visible separators, square controls, flat technical progress bar with an outline.
T['Terminal'] = dict(desc='Terminal: dark charcoal, amber accent, monospace data columns, square outlined controls.',
 BackgroundBrush='#0E100F', SidebarBrush='#121513', SurfaceBrush='#151816', SurfaceAltBrush='#111412',
 SurfaceHoverBrush='#1B1F1C', SurfacePressedBrush='#232823', BorderBrush='#252B27', BorderStrongBrush='#3A443D',
 TextBrush='#DCE2DD', TextSecondaryBrush='#95A098', MutedBrush='#67726A', DisabledBrush='#3F4741',
 AccentBrush='#D9A548', AccentHoverBrush='#E4B35C', AccentPressedBrush='#C49237', AccentSoftBrush='#2A2416', AccentTextBrush='#0E100F',
 OkBrush='#6DBF86', WarnBrush='#DE7C52', BadBrush='#E05A57', InfoBrush='#6FA6D8',
 SelectionBrush='#232016', SelectionTextBrush='#F1E7CF', InputBrush='#0B0D0C', InputBorderBrush='#2C332E', InputFocusBrush='#D9A548',
 ProgressTrackBrush='#0B0D0C', ProgressFillBrush='#D9A548', ProgressBorderBrush='#3A443D',
 ToolbarBrush='#0E100F', ToolbarBorderBrush='#252B27', CardBrush='#121513', CardBorderBrush='#2C332E',
 IconBrush='#A9B3AC', IconMutedBrush='#5D675F', PopupBrush='#151816', ScrollThumbBrush='#2F3731', ScrollThumbHoverBrush='#46504A',
 NavSelectedBrush='#1B1F1C', NavSelectedTextBrush='#F1E7CF', GridLineBrush='#1E2320', RowAltBrush='#00000000',
 HeaderBrush='#111412', HeaderTextBrush='#7D887F', HeaderBorderBrush='#3A443D',
 ControlRadius='2', CardRadius='3', SmallRadius='1', PopupRadius='2', ProgressRadius='0', ProgressHeight='6',
 ProgressBorderThickness='1', ListGridLines='Horizontal', NavIndicatorVisibility='Visible', DataFont=MONO, HeaderFont=MONO)

for name, t in T.items():
    missing = [k for k in BRUSHES + SHAPES if k not in t]
    if missing: sys.exit(f'{name} misses {missing}')
    lines = ['<!-- Generated theme tokens. Every theme defines the same keys; the UI only uses these semantic names. -->',
             f'<!-- {t["desc"]} -->',
             '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"',
             '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"',
             '                    xmlns:sys="clr-namespace:System;assembly=mscorlib">']
    for k in BRUSHES:
        lines.append(f'    <SolidColorBrush x:Key="{k}" Color="{t[k]}" />')
    for k in ['ControlRadius','CardRadius','SmallRadius','PopupRadius','ProgressRadius']:
        lines.append(f'    <CornerRadius x:Key="{k}">{t[k]}</CornerRadius>')
    lines.append(f'    <sys:Double x:Key="ProgressHeight">{t["ProgressHeight"]}</sys:Double>')
    lines.append(f'    <Thickness x:Key="ProgressBorderThickness">{t["ProgressBorderThickness"]}</Thickness>')
    lines.append(f'    <DataGridGridLinesVisibility x:Key="ListGridLines">{t["ListGridLines"]}</DataGridGridLinesVisibility>')
    lines.append(f'    <Visibility x:Key="NavIndicatorVisibility">{t["NavIndicatorVisibility"]}</Visibility>')
    lines.append(f'    <FontFamily x:Key="DataFont">{t["DataFont"]}</FontFamily>')
    lines.append(f'    <FontFamily x:Key="HeaderFont">{t["HeaderFont"]}</FontFamily>')
    lines.append('</ResourceDictionary>')
    open(os.path.join(OUT, name + '.xaml'), 'w', encoding='utf-8').write('\n'.join(lines) + '\n')
print('ok', len(BRUSHES), 'brushes,', len(SHAPES), 'shape tokens per theme')
