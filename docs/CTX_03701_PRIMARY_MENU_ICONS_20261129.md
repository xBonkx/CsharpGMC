# CTX-037.01 — primary menu icon source parity, 29.11.2026

Pinned Python: [90df9b26](https://github.com/xBonkx/gmcsmeta/tree/90df9b265950ff52bb49a04ec3f3c50343ee99a7). C# base: `3f1e5f1263a1952e233a43d0bb378bfbc182fc89`.

Reviewed primary icon call sites (not a runtime pixel comparison):

| Python source | C# source | Source result |
|---|---|---|
| main_window.py:894–929 | MainWindow.xaml.cs: object/tree menus | Corresponding create/import/rename/properties/access/orders/archive/delete, convert/copy/rates/DS/export/compare/history actions use existing shared FolderPlus/FilePlus/Upload/Edit/Users/File/Check/History/Trash/Duplicate/Copy/Download/List. C# transfer between independent legal cards/groups has a different scope and is retained as an extension, not claimed as a Python object-transfer pair. No edits to reserved workspace file. |
| main_window.py:1244–1285 | MainWindow.Navigation.cs | Main popup already aligned in MainMenuPopupIconParitySourceTests, including text-only options and C# metal register extension. SQL Server backup information differs from Python local file backup actions; preserved. |
| kp_editor.py:278–307, 410–419 | EstimateView.DocumentActions.cs, EstimateView.xaml.cs | Shared icon names already aligned, Stage corresponds to Python sub. SQL refresh/sort/import-file and other C# extensions unchanged. |
| kp_editor.py:2383–2432 | EstimateView.TemporaryView.cs | Correct four mismatched glyphs: RowPlus, Stage (sub), Layers, Indent. Remaining equivalent copy/paste/duplicate/indent/outdent/layers/check/edit/undo/trash reviewed. |
| proc_view.py:203–237, 287–292, 1616–1632 | ProcurementPane.Navigation.cs, ProcurementPane.xaml.cs | Matched supplier Building, order/request File, out Upload, shop Settings, due History, extra Plus, DS FilePlus, import Upload, export Download; plain status/return actions retain no icon. C# additional warehouse flow stays distinct. |
| stages_dialog.py:313–326, 474–490; stage_mode.py:268–282 | StagesDialog.xaml.cs, EstimateView.InlineStages.cs | Money and target List, neutral X for clear, danger Trash for delete. File/Edit/Download/Plus remain. Computed rest protected in C#; no mutation change. |
| ks_view.py:557–587, 1661–1694 | ActsEditorView.xaml.cs, ActsEditorView.ExtraMenu.cs | VOR/group/all Download, extra Plus, delete Trash, issued Upload, fill Check; row close Check, clear danger X; volume/formula copy already text-only; extra edit and three moves now text-only like Python. Existing C# pre-sign/discount/section commands retained as extensions. |

Existing ToolbarIcons.xaml reuses shared 24-unit geometry for the corrected glyphs, SvgGlyphPath 1.9 DIP stroke and round caps/join, VectorGlyph 18 DIP. No new geometry, menu text, permission/selection checks, actions, SQL, file paths or resources changed. Exact runtime color/scale/disabled state and paired screenshots remain acceptance work. MainWindow reserved routes not modified. Six xUnit source cases authored (four theory + two facts), not executed; .NET/WPF unavailable. Parent CTX-037 remains PARTIAL until other dynamic menus (.02) are implemented. No claim of DONE.
