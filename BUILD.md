# Сборка Artas для Windows

Для работы с исходниками нужны **Windows x64**, Git, **Python 3.12 x64** с командой `py` и **.NET SDK 10.0.405** или более новый патч ветки 10.0.4xx. Версию SDK задаёт [global.json](global.json). Комплект Qt устанавливается вместе с PySide6.

## Из чистой копии до первого окна

Откройте PowerShell в папке, где хотите разместить проект. При первом запуске нужен интернет для загрузки зависимостей.

```powershell
git clone https://github.com/kasievabdulla3-bit/Artas.git
cd Artas
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r src/Artas.Desktop/requirements-build.txt
dotnet build Artas.slnx
.\.venv\Scripts\python.exe src/Artas.Desktop/launcher.py
```

Команды запускают приложение прямо из исходников. Активировать виртуальное окружение и устанавливать Qt SDK отдельно не требуется. После правок в C# повторите `dotnet build Artas.slnx`. После правок в Python или QML перезапустите приложение. Перед пересборкой закройте Artas через меню значка в трее.

На первом запуске Artas скачает Whisper для распознавания речи и llama.cpp для локального запуска моделей. Языковую модель для чата можно скачать в разделе «Модели» или подключить собственного провайдера. Для сборки и самопроверки ключи API и модели не нужны.

## Проверка

Из корня проекта после сборки выполните команды в PowerShell.

```powershell
$python = (Resolve-Path .venv\Scripts\python.exe).Path
$env:PYTHONUTF8 = '1'
$env:PYTHONPATH = (Resolve-Path src/Artas.Desktop).Path
dotnet test Artas.slnx --no-build
& $python -m ruff check src/Artas.Desktop tests/desktop
& $python -m ruff format --check --line-length 108 src/Artas.Desktop tests/desktop
& $python -m unittest discover -s tests/desktop
& $python tests/desktop/smoke_engine.py
& $python tests/desktop/smoke_shell.py
& $python tests/desktop/smoke_workspace.py
& $python tests/desktop/smoke_portable.py
& $python src/Artas.Desktop/launcher.py --self-test
```

Интеграционные тесты открывают окна и используют временные профили. Для проверки одного только запуска достаточно последней команды.

## ZIP и установщик

Для ZIP со встроенными Python, Qt и .NET выполните из корня проекта

```powershell
.\installer\windows\publish.ps1 -Python .\.venv\Scripts\python.exe
```

Для сборки установщика потребуется Inno Setup 6. Пример для стандартного пути установки

```powershell
.\installer\windows\publish.ps1 -Python .\.venv\Scripts\python.exe -Installer -OutputName Artas-Setup -Compiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

Скрипт собирает файлы локально, запускает самопроверку и при выборе `-Installer` проверяет установку во временной папке. ZIP и контрольные суммы будут в `artifacts\Artas-Qt`, во втором примере — в `artifacts\Artas-Setup`. Установщик лежит в подпапке `installer`. Для повторной сборки выберите новое имя через `-OutputName`.

## Где что лежит

| Путь | Назначение |
| --- | --- |
| `src/Artas.Desktop` | Интерфейс PySide6, элементы QML, остров и настройки |
| `src/Artas.Engine` | Запуск ядра .NET и связь с интерфейсом |
| `src/Artas.Core` | Разбор команд, сценарии выполнения и проверки |
| `src/Artas.Execution`, `src/Artas.Automation`, `src/Artas.Perception` | Файлы, приложения, автоматизация и доступный текст окон |
| `src/Artas.AI`, `src/Artas.Infrastructure`, `src/Artas.Integrations` | Модели, голос, хранилища и интеграции |
| `tests/csharp`, `tests/desktop` | Тесты ядра и интерфейса |

## Перед отправкой изменений

При запуске из исходников Artas создаёт `data/` и `models/` в корне проекта. При первом запуске без папки `data/` он может скопировать старый профиль из `%APPDATA%\artas`. В нём могут быть личные сообщения, настройки и пути к файлам.

Проверяйте `git status --short` и `git diff --cached`. Оставляйте профиль, модели, ключи, журналы и готовые сборки вне коммита. Для примеров используйте вымышленные данные. Правила проекта описаны в [CONTRIBUTING.md](CONTRIBUTING.md).
