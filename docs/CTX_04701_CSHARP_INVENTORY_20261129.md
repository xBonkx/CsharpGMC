# CTX-047.01 — C# WPF menu and keyboard source inventory, 29.11.2026

Pinned C# revision: [1d7e4dbfd74c3d158fd0332d46f9a3ab2fa58e13](https://github.com/xBonkx/CsharpGMC/tree/1d7e4dbfd74c3d158fd0332d46f9a3ab2fa58e13). The non-truncated recursive Git tree contains **1,173** tracked C#/XAML blobs. All paths are accounted for: **332** actual App/Launcher sources read in full, **841** non-UI project/test/developer-tool paths explicitly excluded as independent installed UI routes. This is the inventory deliverable, not a feature change or command-level parity certification.

- [Source candidate inventory](CTX_04701_CSHARP_INVENTORY_20261129.json): 312 App + 20 Launcher source files, all read at the pinned revision, including 135 zero-candidate files. 70,989 physical lines, 3,855,023 UTF-8 bytes. Each fetched file SHA and byte length checked against tree. 19 batches combined without gaps; unique sorted path list, line bounds, unique per-file candidate lines, and final exact tree/blob/size correspondence checked. No generated headers in selected files.
- [Explicit exclusion register](CTX_04701_CSHARP_EXCLUDED_20261129.json): exact path/blob/size and reason for every remaining C#/XAML file: 289 platform-neutral Core files, 4 console CLI files, 534 test/acceptance harness files, 14 developer-tool files. Core/CLI and tool project references checked. ReleaseBuilder is WPF but a separate developer utility, not an installed GMC-Smeta or Launcher user route. Test/harness and Core references may be followed as supporting implementation evidence when reviewing actual commands. Their contents were not scanned in this package; do not interpret exclusion as proof that no matching lexical tokens exist.
- No missing, duplicate or unclassified paths. The selected source candidates have an exact line number, category list, lexical role, and trimmed source line. The unique stable identity is (pinned revision, path, physical line); for existing menu_inventory.py command mapping, the corresponding csharp candidate ID is SHA256 of the UTF-8 string csharp + NUL + revision + NUL + path + NUL + decimal line. Additional categories may include lines outside the older scanner's vocabulary.

| Lexical role | Candidate lines |
|---|---:|
| Runtime UI candidate | 2012 |
| Collection binding/population | 446 |
| Comment or region | 16 |
| Resource or style | 52 |
| Definition | 4 |
| Total | 2530 |

Overlapping category counts: menu 185, route 94, keyboard 42, dialog 509, editor 713, factory 257, default/focus 371, dynamic 547. A candidate line is not a distinct menu command. UI candidates include generic collection population and property access; roles describe lexical context, not a behavioral or permission verdict.

## Reproducible scan rules

Physical lines split by CRLF, LF or CR, removing the terminal empty element for a trailing newline. Case-sensitive JS word-boundary regex matching, categories retained in this order; XAML additionally includes the exact pattern `\bCommand\s*=` in keyboard. All matching rows retained, including comments/styles. Classification precedence: comment or region prefix; import declaration; XAML style/resource declaration; type declaration; dynamic-only ItemsSource/Items.Add; otherwise runtime UI candidate. Exact rules:

- menu: \b(?:ContextMenu|MenuItem|Menu|Popup|NotifyIcon|ToolStripMenuItem|ContextMenuStrip)\b
- route: \b(?:ContextMenuOpening|ContextMenuClosing|MouseRightButton(?:Down|Up)|PreviewMouseRightButton(?:Down|Up)|MouseButton\.Right|PlacementTarget|IsOpen)\b
- keyboard: \b(?:KeyBinding|InputBinding|InputGestureText|PreviewKeyDown|KeyDown|Key\.Apps|Key\.F10|RoutedCommand|RoutedUICommand|CommandBinding|Command\s*=)\b
- dialog: \b(?:ShowDialog|MessageBox\.Show|OpenFileDialog|SaveFileDialog|OpenFolderDialog)\b
- editor: \b(?:TextBox|RichTextBox|PasswordBox|DataGridTextColumn)\b
- factory: \b(?:AddMenuItem|CreateMenuItem|BuildMenu|CreateMenu|AddAction|MenuCommand|ContextMenuTarget|TableColumnMenu)\b
- default_focus: \b(?:IsDefault|IsCancel|Keyboard\.Focus|FocusManager|TabIndex|DialogResult|Key\.Enter|Key\.Escape|Key\.Return|Key\.F2|Key\.F4|Key\.Delete|KeyboardNavigation|PreviewTextInput)\b
- dynamic: \b(?:ContextMenuIcons|AddContextMenu|ShowContextMenu|ShowInlineStageMenu|AppendDynamicMenu|BuildContextMenu|CreateContextMenu|Items\.Add|ItemsSource|CommandBindings|InputBindings)\b

## Boundary and downstream work

Actual complete pinned WPF source scan and exclusion accounting completed using GitHub contents because the container cannot clone the repository. This is lexical inventory/classification, not a manual end-to-end semantic audit of each command, nor a substitute for CTX-047.03/CTX-048.02–03 command-by-command mapping or CTX-045 dialog behavior. Dynamic indirection, default WPF editor commands and incidental matches require semantic review in those tasks. Existing menu_inventory.py was not run against a full local clone. No runtime source, DB, SQL, WPF, test execution or release change. No DONE claim. Parent CTX-047 remains PARTIAL.

## Контрольная приёмка CTX-047.01 и CTX-048.01 — 03.12.2026

На checkout `3c19c02d` независимо сверены артефакты CTX-047.01 с исходным Git-деревом `1d7e4dbf`: **1173/1173** уникальных путей с совпадающими blob SHA и размером, 332 исходника UI, 841 исключение с причиной. По каждому из 332 исходников повторно вычислен набор совпадающих строк и категорий по опубликованным правилам. Совпало **2530/2530** кандидатов по номерам, категориям, тексту и итогам по ролям. Это приёмка инвентаризации, не семантическая классификация команд.

CTX-048.01: `python3 -m unittest discover -s tools/local-qa -p 'test_menu_inventory.py' -v`, Python 3.12.16, **6/6 PASS**. Проверены схема и покрытие, повторные/неизвестные идентификаторы, ссылки revision/path/line/scope, обязательные реальные ссылки реализации для MATCH, запрет неполного покрытия в строгом режиме. Сканирование и валидация работали на временных Git-репозиториях тестов; это не подтверждает заполнение манифеста всех команд.

Дочерние CTX-047.01 и CTX-048.01 приняты. Родители и прочие дочерние статусы не изменены; семантическое сопоставление, живой GUI, SQL и релиз не проверялись.
