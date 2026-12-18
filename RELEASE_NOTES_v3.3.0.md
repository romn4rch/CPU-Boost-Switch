# CPU Boost Switch v3.3.0 — Advanced Boost Control

## Новое

- **Режим Boost для каждого профиля и источника питания.** Для «Экономии»,
  «Баланса» и «Максимума» можно отдельно выбрать `PERFBOOSTMODE` от 0 до 6
  для сети и батареи. Изменение активного профиля применяется сразу, если
  его не перекрывает игра, термозащита или ручная команда.
- **Настраиваемый игровой режим.** Для каждой игры можно выбрать режим 2, 4
  или 5 либо оставить профиль «Максимум». При нескольких запущенных играх
  действует последняя запущенная; после её закрытия возвращается следующая,
  а после выхода из всех игр восстанавливается исходный режим или выбранный
  автоматический профиль по источнику питания.
- **Команды запуска.** Добавлены `--profile eco|balance|max`,
  `--boost 0-6`, `--boost-ac 0-6` и `--boost-dc 0-6`. Команды передаются
  работающему экземпляру; ручной режим Boost сохраняется до выбора профиля.
- **Цикл профилей.** В настройках горячих клавиш можно назначить действие
  «Цикл профилей» (по умолчанию не назначено): Экономия → Баланс → Максимум.
- **Мониторинг мощности и троттлинга.** На странице мониторинга отображается
  мощность пакета CPU, если датчик доступен, и возможный троттлинг при высокой
  температуре и частоте ниже среднего за сеанс.

## New features

- **Boost mode per profile and power source.** Choose `PERFBOOSTMODE` 0–6
  independently for AC and battery on Economy, Balanced and Maximum. Changes
  to the active profile apply immediately unless a game, thermal protection
  or a manual command has higher priority.
- **Configurable game mode.** Select mode 2, 4 or 5 for each game, or keep the
  Maximum profile. The most recently started game takes priority; when it
  closes, the next running game takes over, and the original mode (or the
  selected automatic power-source profile) is restored after all games exit.
- **Command-line control.** Added `--profile eco|balance|max`,
  `--boost 0-6`, `--boost-ac 0-6` and `--boost-dc 0-6`. Commands are forwarded
  to an existing instance; a manual Boost mode remains active until a profile
  is selected.
- **Cycle profiles hotkey.** Assign the optional “Cycle profiles” action to
  step through Economy → Balanced → Maximum (unassigned by default).
- **Power and throttling monitoring.** The Monitoring page displays CPU
  Package Power when available and indicates possible throttling when
  temperature is high and clock speed is below the session average.

## Downloads

- `CPUBoostSwitch_Setup_3.3.0.exe`: installer.
- `CPUBoostSwitch_Portable_3.3.0.exe`: portable, self-contained single-file build (win-x64).
- `SHA256SUMS.txt`: SHA-256 checksums.

## Requirements

Windows 10/11 x64. Administrator rights are required to manage power plans.
LibreHardwareMonitorLib package-power readings require compatible sensors;
temperature accuracy still depends on the optional PawnIO driver.
