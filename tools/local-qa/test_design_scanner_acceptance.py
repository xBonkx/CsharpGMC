"""QA-01–05: executable acceptance of scanner output, not visual parity."""
import csv
import tempfile
import unittest
from pathlib import Path

import design_audit as audit
import visual_evidence as icons


class DesignScannerAcceptance(unittest.TestCase):
    def test_xaml_locations_values_and_context(self):
        rows = audit.xaml_inventory('<Grid>\n<TextBlock Margin="4" Padding="2" '
                                    'FontSize="14"/>\n</Grid>', 'screen.xaml')
        self.assertEqual({'Margin', 'Padding', 'FontSize'}, {r['attribute'] for r in rows})
        for row in rows:
            self.assertEqual(('screen.xaml', 2, 'Grid/TextBlock', 'REVIEW'),
                             (row['file'], row['line'], row['context'], row['status']))
            self.assertTrue(row['value'])

    def test_dynamic_factories_panels_and_properties(self):
        source = ('var p = new StackPanel { Margin = new Thickness(8) };\n'
                  'var f = new FrameworkElementFactory(typeof(TextBlock));\n'
                  'f.SetValue(TextBlock.FontSizeProperty, 14);\n'
                  'p.SetResourceReference(FrameworkElement.MarginProperty, "LayoutPageMargin");')
        rows = audit.cs_inventory(source, 'screen.cs')
        self.assertEqual({'new StackPanel', 'new Thickness', 'new FrameworkElementFactory'},
                         {r['value'] for r in rows if r['kind'] == 'cs-creation'})
        self.assertTrue(any(r['attribute'] == 'Margin' and r['line'] == 1 for r in rows))
        self.assertTrue(any(r['line'] == 3 and r['kind'] == 'cs-property-api' for r in rows))
        self.assertTrue(any(r['line'] == 4 and r['status'] == 'RESOURCE' for r in rows))
        self.assertTrue(all(r['file'] == 'screen.cs' and r['context'] for r in rows))

    def test_icon_roles_distinguish_local_size_from_shared_geometry(self):
        source = ('<Grid><Path Width="13" Height="15" Stretch="Fill"/>'
                  '<Viewbox Width="18" Height="18"><Canvas Width="24" Height="24">'
                  '<Path Style="{StaticResource SvgGlyphPath}"/></Canvas></Viewbox></Grid>')
        rows = [r for r in audit.xaml_inventory(source, 'icons.xaml') if r['kind'] == 'path-role']
        self.assertEqual(['REVIEW', 'SHARED_CANVAS_ROLE'], [r['status'] for r in rows])
        self.assertIn('Width=13', rows[0]['value'])
        self.assertIn('Height=15', rows[0]['value'])

    def test_unicode_literal_and_escaped_actions_but_not_formula_or_currency(self):
        self.assertEqual('✓', list(icons.candidates('<Button Content="&#x2713; Готово"/>', '.xaml'))[0]['symbols'])
        self.assertEqual('→', list(icons.candidates(r'item.Header = "\u2192 Перейти";', '.cs'))[0]['symbols'])
        for label in ('Сумма × 2', 'Цена, ₽', '{Binding Value}', 'Удалить'):
            self.assertEqual([], list(icons.candidates(f'<TextBlock Text="{label}"/>', '.xaml')))
        self.assertEqual('SEMANTIC_OR_EMBEDDED',
                         list(icons.candidates('<TextBlock Text="Статус ✓"/>', '.xaml'))[0]['status'])

    def test_grid_default_local_resource_and_text_alignment(self):
        source = ('<DataGrid><DataGrid.Columns>'
                  '<DataGridTextColumn ElementStyle="{StaticResource Money}" CellStyle="LocalCell"/>'
                  '</DataGrid.Columns><DataGrid.Resources><Style TargetType="TextBlock">'
                  '<Setter Property="TextAlignment" Value="Right"/>'
                  '</Style></DataGrid.Resources></DataGrid>')
        rows = audit.xaml_inventory(source, 'grid.xaml')
        self.assertTrue(any(r['attribute'] == 'Style' and 'implicit/default' in r['value'] for r in rows))
        self.assertTrue(any(r['attribute'] == 'ElementStyle' and r['status'] == 'RESOURCE' for r in rows))
        self.assertTrue(any(r['attribute'] == 'CellStyle' and r['value'] == 'LocalCell' for r in rows))
        self.assertTrue(any(r['attribute'] == 'TextAlignment' and r['value'] == 'Right' for r in rows))

    def test_scan_excludes_build_output_and_reports_invalid_xml(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            app = root / 'src' / 'GmcSmeta.App'
            (app / 'obj').mkdir(parents=True)
            (app / 'bin').mkdir()
            (app / 'obj' / 'generated.xaml').write_text('<broken>', encoding='utf-8')
            (app / 'bin' / 'generated.cs').write_text('new Thickness(999);', encoding='utf-8')
            (app / 'screen.xaml').write_text('<Grid Margin="8"/>', encoding='utf-8')
            (app / 'broken.xaml').write_text('<Grid>', encoding='utf-8')
            out = root / 'out'
            out.mkdir()
            result = audit.inventory(root, out)
            self.assertEqual(1, result['design_parse_errors'])
            with (out / 'design-inventory.csv').open(encoding='utf-8-sig', newline='') as stream:
                rows = list(csv.DictReader(stream))
            self.assertEqual({'src/GmcSmeta.App/screen.xaml', 'src/GmcSmeta.App/broken.xaml'},
                             {r['file'] for r in rows})
            self.assertTrue(any(r['status'] == 'ERROR' for r in rows))


if __name__ == '__main__':
    unittest.main()
