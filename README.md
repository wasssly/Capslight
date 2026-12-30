<div align="center">

<img src="src/Capslight/Assets/Capslight.png" width="128" alt="Capslight">

# Capslight

**«Остров» в верхней части экрана Windows в духе Dynamic Island.**<br>
Музыка, уведомления, таймер и полка для файлов. Всё двигается на пружинах.

[Русский](README.md) · [English](README.en.md)

[![Release](https://img.shields.io/github/v/release/wasssly/Capslight?display_name=tag&sort=semver&label=release&color=6C63FF)](https://github.com/wasssly/Capslight/releases)
[![CI](https://github.com/wasssly/Capslight/actions/workflows/build.yml/badge.svg)](https://github.com/wasssly/Capslight/actions/workflows/build.yml)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows11&logoColor=white)](https://github.com/wasssly/Capslight)
[![.NET](https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/license-MIT-2EA44F)](LICENSE)

[**Скачать**](https://github.com/wasssly/Capslight/releases) · [Возможности](#главное) · [Управление](#управление) · [Документация](#документация) · [Сборка](#сборка-из-исходников)

</div>

<br>

> Capslight не связан с Apple. Dynamic Island — торговая марка Apple Inc.

## Главное

<table>
  <tr>
    <td valign="top" width="33%"><b>Музыка</b><br>Любой плеер с медиаклавишами: обложка, живой спектр по реальному звуку, синхронный текст песен, перемотка. Локальные плееры (foobar2000, AIMP, VLC и другие) тоже.</td>
    <td valign="top" width="33%"><b>Уведомления</b><br>Telegram, Discord, почта и другие приложения: сообщения, звонки, упоминания. Зарядка, сеть, VPN, файл в «Загрузках», будильники и календарь.</td>
    <td valign="top" width="33%"><b>Время</b><br>Несколько таймеров с названиями и пресетами, секундомер, помодоро и будильники, мягкие мелодии окончания. Таймер отделяется в «пузырь» рядом с островом, пока играет музыка.</td>
  </tr>
  <tr>
    <td valign="top" width="33%"><b>Главная панель</b><br>Часы, быстрые действия, состояние системы (процессор, память, диск, сеть), список окон, будильники и история уведомлений.</td>
    <td valign="top" width="33%"><b>Буфер и полка</b><br>История скопированного (текст, файлы, картинки) и полка: перетащите файл на остров, и он лежит там сутки.</td>
    <td valign="top" width="33%"><b>Приватность</b><br>
      Для поиска текста песни название и исполнитель отправляются на lrclib.net.
      Если текста нет, поиск продолжается в Deezer, Kugou и LRCMUX.
      Дополнительные источники можно отключить.
      Автоматическую проверку обновлений на GitHub можно отключить в настройках.
      Перевод изменений выключен по умолчанию. Если включить его в разделе «Язык и данные», при открытии списка в английском интерфейсе Google Translate (translate.googleapis.com) получит только публичные пункты без перевода и увидит IP-адрес. Переводы сохраняются локально.
      Для записи экрана Capslight скачивает ffmpeg с gyan.dev только с вашего согласия.
      Буфер по умолчанию живёт до выхода, на диск ничего не пишется.
    </td>
  </tr>
</table>

Все возможности подробно: [docs/FEATURES.md](docs/FEATURES.md).

## Установка

Нужны Windows 10 (19041+) или 11. Скачайте `Capslight-v<версия>-win-x64.zip` из [Releases](https://github.com/wasssly/Capslight/releases), распакуйте в постоянную папку и запустите `Capslight.exe` (установка и .NET не нужны, всё внутри). Автозапуск включается в настройках.

Чтобы остров видел уведомления из центра уведомлений Windows, есть разовая настройка, см. [docs/NOTIFICATIONS.md](docs/NOTIFICATIONS.md). Telegram и Discord она не требует.

## Управление

| Действие | Что происходит |
|---|---|
| Клик по острову | раскрыть или свернуть |
| Клик по «пузырю» рядом с островом | открыть его модуль (например, таймер при играющей музыке) |
| Свайп влево / вправо по острову | предыдущий / следующий трек |
| Свайп вверх по раскрытому острову | свернуть |
| Колесо мыши над островом | громкость; при выборе минут таймера: минуты |
| Shift + колесо над островом | яркость экрана (ноутбук и внешний монитор) |
| Ctrl + колесо над островом | переключить источник музыки |
| Клик по цифрам таймера | набрать время с клавиатуры, Enter запускает |
| Правый клик | меню острова: таймер, автозапуск, настройки, перезапуск, выход |
| Значок в трее | клик раскрывает остров; правый клик: скрыть остров, настройки, автозапуск, выход |
| Перетащить файл на остров | добавить на полку |
| Навести курсор на остров | остров «надувается», при нажатии «сжимается» |

## Настройки

Правый клик по острову, «Настройки» (вверху поле поиска). Всё применяется сразу, без перезапуска: модули, язык, фон острова (чёрный, белый, цвет обоев или обложки трека), стиль иконок (Duotone, Outline, Bold, Fill, Thin), «Снизить движение», монитор, размер и положение острова, что показывает пустой остров, какие уведомления нужны. Значения лежат в `%APPDATA%\Capslight\settings.json` (копию можно сохранить и загрузить в «Система»), журнал в `%LOCALAPPDATA%\Capslight\Logs` (кнопка в настройках открывает папку).

## Документация

- [Возможности](docs/FEATURES.md)
- [Уведомления Windows, Telegram и Discord](docs/NOTIFICATIONS.md)
- [Перемотка плееров](docs/PLAYERS.md)
- [Дизайн](docs/DESIGN.md)
- [Обновления](docs/UPDATES.md)
- [Устройство проекта](docs/ARCHITECTURE.md)

## Сборка из исходников

Нужен [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet run --project src/Capslight             # запуск
dotnet run --project src/Capslight -- --demo   # демо: остров сам проходит по всем состояниям
dotnet publish src/Capslight -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Тег вида `v1.0.0` (или `v1.0.0-beta.1` для беты) запускает GitHub Actions: сборка, пакет идентичности и публикация в Releases архива `Capslight-v<версия>-win-x64.zip` и отдельного `Capslight.exe`; заметки к релизу берутся из [changelog.json](changelog.json).

## Благодарности и лицензии

Capslight распространяется под лицензией MIT, см. [LICENSE](LICENSE). Сторонние компоненты (иконки Phosphor, шрифт Inter, NAudio и другие) перечислены в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Идеи интерфейса и функций навеяны открытыми проектами [mihailkotovski/DynamicIsland](https://github.com/mihailkotovski/DynamicIsland), [jackson-storm/dynamicnotch](https://github.com/jackson-storm/dynamicnotch), [Lakr233/NotchDrop](https://github.com/Lakr233/NotchDrop), [TheBoredTeam/boring.notch](https://github.com/TheBoredTeam/boring.notch), [lo-cafe/nootch-oc](https://github.com/lo-cafe/nootch-oc) и [jordibruin/Dynamic-Islands](https://github.com/jordibruin/Dynamic-Islands). Код из них не копировался. Эквалайзер и набор иконок перенесены из [Lumisense](https://github.com/wasssly/Lumisense).
