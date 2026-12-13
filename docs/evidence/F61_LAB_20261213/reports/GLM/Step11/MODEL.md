# Step11 — композиция раннего startup-чтения и принятой Step8

13.12.2026. Цель: проверить суммарный путь двух независимых уже сохранённых оптимизаций, а не заново реализовать ранний SQL или Materials batch/cache. Step6b раньше ускорял workspace-ready≈28%, но не был общей основой из-за сетевого хвоста; Step8 принят отдельно за уменьшение повторного чтения Материалов. Комбинация ранее не тестировалась.

Шесть файлов из Results/GLM/Step6/Cumulative, отличающихся от Step4: MainWindow.StartupRead.cs, MainWindow.xaml.cs, Core/Domain/StartupReadLease.cs и три lease/lifecycle/cancellation теста. Все остальные Step8-файлы сохранить побайтно. Это Step4+Step6b+Step8, без Step5/9. Ранний read остаётся owned lease, cancellation+close retirement, Dispatcher yield перед принятием результата, SQL вне UI, публикация по прежним guards. Writer/финансы/Undo не меняются.

Проверки: targeted lease/navigation/source guards плюс Materials projection; StartupProbe реальный Close до/после/во время/ошибки; затем одинаковый FirstMaterials ABBA–ABBA по4 fresh процесса в retained fixture. Обоим SqlPooling=Enabled по результатам Step10, без профилирования. Нельзя сравнивать абсолютные цифры с предыдущими Disabled-блоками как одинаковые условия. Snapshot должен быть неизменен, TLS строгий, hosts/DB deletion запрещены.

Сохранить source diff/cumulative/package и отрицательные результаты. Если общего выигрыша/правильности нет, восстановить Source/GLM к Step8; выигрыш workspace отдельно не выдавать за всю сетевую приёмку. Двухклиентные writes/полный релизный прогон этим блоком не покрываются.
