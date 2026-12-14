# KL Corrector: карта проекта

Короткая карта для точечной работы. Сначала ищите нужный символ через `rg`,
затем читайте небольшой диапазон строк. Крупные файлы целиком обычно не нужны.

## Решение

```text
LanguageSwitcher.Core   независимое ядро раскладки и распознавания
LanguageSwitcher        WinForms, трей, глобальный ввод и хранение данных
LanguageSwitcher.Tests  консольный набор проверок и контрольный корпус
```

## Маршруты по задачам

Для работы с выпущенной сборкой открывайте исходники соответствующего тега.
Локальные рабочие заметки `docs/ISSUES.md` и `docs/CURRENT_WORK.md`, если они
есть, не входят в публичный репозиторий.

### Распознавание

- `LanguageSwitcher.Core/Recognition/DecisionEngine.cs` — итоговое решение
  `Keep / Convert / Ambiguous`.
- `LanguageSwitcher.Tests/FieldRecognitionTests.cs` и
  `TestData/field-recognition-20261025.jsonl` — регрессии длительного теста,
  правильные RU/EN во всех контекстах и сравнение словарных порогов.
- `LanguageSwitcher.Core/Recognition/LanguageDetector.cs` — объединение
  языковых признаков.
- `LanguageSwitcher.Core/Recognition/HeuristicScorer.cs` — общие эвристики.
- `LanguageSwitcher.Core/Recognition/FrequencyLexicon.cs` и
  `NGramModel.cs` — частотные и n-граммные оценки.
- `LanguageSwitcher.Core/Input/ShortPhraseBuffer.cs` и
  `Recognition/ShortPhraseRecognizer.cs` — ограниченный контекст одного-трёх
  коротких русских слов перед уверенным словом-якорем.
- `LanguageSwitcher.Core/Rules/TokenClassifier.cs` — ранняя защита URL,
  email, путей, кода и смешанных токенов.
- `LanguageSwitcher.Core/Layout/LayoutMapper.cs` — ЙЦУКЕН ↔ QWERTY.
- `LanguageSwitcher.Core/LanguageData/` — контракт и загрузка языкового пакета.
- `LanguageSwitcher.Core/Models/recognition-data.json` — политика, пороги и
  ссылки на языковые ресурсы.

Действующие требования находятся в `docs/RECOGNITION_CORE_SPEC.md`.
Отдельные границы коротких фраз находятся в
`docs/SHORT_PHRASE_CORRECTION_SPEC.md`.

### Глобальный ввод

- `LanguageSwitcher/Input/GlobalInputController.cs` — основной оркестратор.
- `LanguageSwitcher/Input/GlobalInputController.Privacy.cs` — проверки поля и
  последнее разрешение перед инъекцией.
- `LanguageSwitcher/Input/KeyboardHook.cs` — глобальный keyboard hook.
- `LanguageSwitcher/Input/InputInjector.cs` — единый механизм замены текста и
  безопасного восстановления буфера обмена.
- Обычная замена использует прямой пакет клавиш без Ctrl+V. Старый clipboard
  выбирается явно (`-ClipboardInput`) и изолирован в `.tmp/clipboard-input`;
  его результаты не подтверждают обычную сборку и наоборот.
- `LanguageSwitcher/Input/ManualCorrectionCycle.cs` — переключение ручного
  исправления по кругу.
- `LanguageSwitcher/Input/Privacy/` — определение парольных и неопределённых
  полей.
- `LanguageSwitcher/Layout/KeyboardLayoutService.cs` — чтение и переключение
  активной раскладки, различение Latin/Russian и запоминание последней
  совместимой латинской раскладки.
- `LanguageSwitcher/Input/KeyboardCharacterTranslator.cs` — единый переводчик
  основной клавиатуры и Numpad с физической альтернативой для Break.
- `LanguageSwitcher.Core/Input/WordBuffer.cs` — последнее слово для ручного
  исправления.
- `LanguageSwitcher/Input/CaretWordCandidateExtractor.cs` — безопасное
  выделение одного старого слова из ограниченного текста слева от каретки.
- `LanguageSwitcher.Core/Input/AnalysisTokenBuffer.cs` — токен для автоматики.
- `LanguageSwitcher.Core/Correction/UndoService.cs` — одноразовая отмена.

Полезные точки входа внутри `GlobalInputController`:

```text
ProcessEventAsync
CorrectLastWordAsync
CorrectSelectedTextAsync
AnalyzeCompletedTokenAsync
ApplyAutomaticCorrectionAsync
UndoLastAutomaticCorrectionAsync
CheckInputContextAsync
CanInjectAsync
ResolveHotkey
```

### Настройки, доступ и хранение

- `LanguageSwitcher/Settings/LanguageSwitcherSettings.cs` — редактируемая
  модель и рабочий неизменяемый снимок.
- `LanguageSwitcher/Settings/UserSettingsStore.cs` — загрузка, миграция и
  атомарное сохранение.
- `LanguageSwitcher/Settings/AutoStartService.cs` — автозапуск Windows.
- `LanguageSwitcher/Settings/PendingAccessRequestStore.cs` — нерешённые
  запросы доступа к неопределённым полям.
- `LanguageSwitcher/Input/UnverifiedInputContext.cs`,
  `Notifications/DeferredAccessNotificationQueue.cs` и
  `UI/UnverifiedInputDialog.cs` — запрос решения пользователя.

### Персонализация, статистика и диагностика

- `LanguageSwitcher/Personalization/LearningSignalStore.cs` — сигналы и
  решения персонализации.
- `LanguageSwitcher/Personalization/LearningDecisionIndex.cs` — быстрые
  рабочие индексы решений.
- `LanguageSwitcher/Personalization/LearnedCorrectionResolver.cs` — применение
  подтверждённых решений после явных правил пользователя.
- `LanguageSwitcher/Statistics/UsageStatisticsStore.cs` — только локальные
  дневные счётчики, время работы и пики ресурсов без текста и имён
  приложений.
- `LanguageSwitcher/Diagnostics/CrashReportCollector.cs` — локальные отчёты о
  сбоях и оборванных сеансах.
- `LanguageSwitcher/Diagnostics/SessionDiagnosticDeduplicator.cs` — подавление
  повторов одного диагностического состояния в пределах сеанса.
- `LanguageSwitcher/Diagnostics/RecognitionJournal*.cs` — отдельный включаемый
  журнал конкретных слов, отказов, операций и сбросов буфера, с ограничением
  срока/размера и независимым от статистики согласием на запись.
- `LanguageSwitcher/UI/RecognitionJournalForm.cs` — включение, статус, выбор
  одной из пяти недавних операций для отметки вида сбоя и очистка.
- `Directory.Build.props`: `EnableBetaDiagnostics=false` исключает текстовый
  журнал и его окно из сборки; обычное логирование и сбор статистики отключены,
  диагностические вызовы удалены компилятором. Краши и персонализация остаются.
  Для текущей беты значение по умолчанию true; старые файлы не удаляются.
- `tools/Read-RecognitionJournal.ps1` — локальная месячная сводка причин и
  примеров; вывод может содержать личный текст.

Рабочие файлы пользователя:

```text
%AppData%\LanguageSwitcher\settings.json
%AppData%\LanguageSwitcher\learning.json
%AppData%\LanguageSwitcher\usage-statistics.json
%AppData%\LanguageSwitcher\logs\
%AppData%\LanguageSwitcher\logs\recognition\
%AppData%\LanguageSwitcher\crashes\
```

### Интерфейс

- `LanguageSwitcher/MainForm.cs` — окно, снимок настроек, сохранение, отмена и
  импорт/экспорт.
- `LanguageSwitcher/UI/SettingsNavigationControl.cs` — левая навигация по
  разделам и размещение выбранной страницы.
- `LanguageSwitcher/UI/GeneralSettingsControl.cs`.
- `LanguageSwitcher/UI/ApplicationsSettingsControl.cs`.
- `LanguageSwitcher/UI/ExceptionsSettingsControl.cs`.
- `LanguageSwitcher/UI/ReplacementsSettingsControl.cs`.
- `LanguageSwitcher/UI/SuggestionsSettingsControl.cs` — вход в управление персонализацией.
- `LanguageSwitcher/UI/HotkeysSettingsControl.cs`.
- `LanguageSwitcher/UI/DiagnosticsSettingsControl.cs` — доступ к бета-журналу,
  статистике и отчётам о сбоях; в сборке без бета-диагностики остаются только отчёты.
- `LanguageSwitcher/UI/AboutSettingsControl.cs`.
- `LanguageSwitcher/UI/SettingsFooterControl.cs`.
- `LanguageSwitcher/UI/HeaderPanel.cs` — компактный статус программы.
- `LanguageSwitcher/UI/UiTheme.cs` — общие отступы, цвета и шрифты.

### Запуск из исходников

Чтобы запустить код той же версии, что и установленная программа, откройте
нужный выпуск в [GitHub Releases](https://github.com/Gh0StCK/kl-corrector/releases)
и возьмите его исходники (**Source code**). Ветка `main` может отставать от
выпуска. На Windows x64 с .NET 10 SDK из корня исходников выполните:

```powershell
dotnet run --project .\LanguageSwitcher\LanguageSwitcher.csproj
```

См. также [сборку установщика](USER_GUIDE.md#сборка-установщика-локально).

## Тесты и локальные инструменты

`LanguageSwitcher.Tests/Program.cs` остаётся каталогом проверок. Не читайте его
целиком: ищите отображаемое имя теста через `rg -n`.

```powershell
# быстрый цикл разработки
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-LanguageSwitcher.ps1 -Mode Quick

# одна группа: Recognition, Input, Settings, UI, Personalization, Diagnostics
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-LanguageSwitcher.ps1 -Mode Input

# один или несколько тестов по части имени
dotnet run --project LanguageSwitcher.Tests\LanguageSwitcher.Tests.csproj -- --filter "Undo"

# объяснение решения для одного токена
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Probe-Recognition.ps1 -Token "ghbdtn" -Context ru

# полный обязательный прогон
dotnet run --project LanguageSwitcher.Tests\LanguageSwitcher.Tests.csproj
```

Дополнительные файлы:

- `LanguageSwitcher.Tests/TestRunOptions.cs` — параметры запуска.
- `LanguageSwitcher.Tests/TestGroups.cs` — группы и состав быстрого набора.
- `LanguageSwitcher.Tests/RecognitionProbe.cs` — диагностика одного токена.
- `LanguageSwitcher.Tests/LiveInputCheck.cs` — явный `--live-input`: реальные
  hook/вставка и отдельный тестовый редактор. Перед проверкой закройте основную
  программу и не пользуйтесь клавиатурой, мышью и буфером обмена. Параметры
  сценария и поддерживаемые раскладки проверяйте в коде выбранной версии.
- `LanguageSwitcher.Tests/TestData/recognition-corpus.jsonl` — независимые
  примеры; они не являются рабочим словарём программы.
- `LanguageSwitcher.Tests/TestData/short-phrase-corpus.jsonl` — отдельные
  сбалансированные регрессии короткого контекста.

## Стабильные границы

Без явной задачи не смешивать и не менять одновременно:

- распознавание и WinForms;
- языковые данные и алгоритм;
- явные правила пользователя и изученные предпочтения;
- журнал, агрегированную статистику и персонализацию;
- восстановление раскладки и перевод смысла текста.

Парольное поле всегда блокируется. Неопределённое поле разрешается только для
точного пути приложения после явного решения пользователя.

## Технический долг

- `LanguageSwitcher.Tests/Program.cs` и `GlobalInputController.cs` большие, но
  их механическое дробление без функциональной причины не окупает риск. Для
  работы использовать группы тестов, поиск символов и частичные классы.
- Пороги распознавания не подстраивать под единичный пример. Сначала добавить
  воспроизводимый случай в корпус и проверить независимую часть.
- Источники и лицензии языковых данных сохраняются в
  `THIRD-PARTY-NOTICES.md`; этот файл не сокращать как обычную документацию.

## Текущая измерительная база

Корпус: 373 случая, 290 настроечных и 83 контрольных. Последняя проверенная
база: Precision 100%, Recall 98,1%, ложных исправлений 0. Это ориентир
разработки, а не публичное заявление о качестве релиза. Актуальным источником
цифр всегда является полный запуск тестового измерителя. Отдельный набор
context-free-recognition.jsonl: 36 случаев; контроль словарных форм: 54 478.
context-free-recognition-control.jsonl: 300 проверяемых вариантов; отдельно
фиксируются прежняя ложная замена tot и пропуск слушай.
