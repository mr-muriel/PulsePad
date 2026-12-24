<div align="center">

<img src="docs/banner.svg" alt="PulsePad" width="100%">

<br>

[![Release](https://img.shields.io/github/v/release/mr-muriel/PulsePad?style=for-the-badge&color=2e8cff&label=%D0%B2%D0%B5%D1%80%D1%81%D0%B8%D1%8F)](https://github.com/mr-muriel/PulsePad/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/mr-muriel/PulsePad/total?style=for-the-badge&color=50cdff&label=%D1%81%D0%BA%D0%B0%D1%87%D0%B8%D0%B2%D0%B0%D0%BD%D0%B8%D0%B9)](https://github.com/mr-muriel/PulsePad/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/mr-muriel/PulsePad/build.yml?style=for-the-badge&label=%D1%81%D0%B1%D0%BE%D1%80%D0%BA%D0%B0)](https://github.com/mr-muriel/PulsePad/actions/workflows/build.yml)
[![License](https://img.shields.io/github/license/mr-muriel/PulsePad?style=for-the-badge&color=6b7280)](LICENSE)

![Windows](https://img.shields.io/badge/Windows%2010%20%2F%2011-0078D4?style=flat-square&logo=windows&logoColor=white)
![.NET 8](https://img.shields.io/badge/.NET%208-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/WPF-68217A?style=flat-square)
![C++](https://img.shields.io/badge/C%2B%2B-00599C?style=flat-square&logo=cplusplus&logoColor=white)

**Саундборд для Discord и игр с мгновенным повтором голоса — как Instant Replay у NVIDIA, только для звука.**

[**⬇ Скачать**](https://github.com/mr-muriel/PulsePad/releases/latest) ·
[Возможности](#-возможности) ·
[Установка](#-установка) ·
[Руководство](docs/GUIDE.md) ·
[Сборка](#-сборка-из-исходников)

</div>

---

PulsePad постоянно держит в памяти последние секунды **вашего голоса и звука компьютера** — друзей в Discord, игры, видео. Сказали что-то смешное? Одна клавиша — и момент сохранён в библиотеку и уже звучит у собеседников.

<div align="center">
  <img src="docs/screenshots/main.png" width="49%" alt="Главное окно">
  <img src="docs/screenshots/overlay.png" width="49%" alt="Оверлей поверх игры">
</div>

## ✨ Возможности

<table>
<tr>
<td width="50%" valign="top">

### ⟲ Мгновенный повтор
Буфер до 5 минут: микрофон, весь звук ПК или отдельные приложения — каждое на своей дорожке, синхронно. Выделили кусок на волне → «Сохранить и включить». Быстрый повтор без окна — одна клавиша прямо в игре.

</td>
<td width="50%" valign="top">

### 🎮 Оверлей поверх игры
`Alt+X` — сохранить последние 15 с / 30 с / 1 мин, голос в эфир, плеер и все звуки с фильтрами по категории, дате, длительности и источнику.

### ◎ Круговое меню
`Alt+C` — держите клавишу, ведите мышь к звуку, отпустите. Колесо листает категории.

![Круговое меню](docs/screenshots/radial.png)

</td>
</tr>
<tr>
<td valign="top">

### 🎙 Звуки прямо в Discord и игры
Как в Soundpad: PulsePad подмешивает звук в микрофон выбранных приложений. Без кабелей, драйверов и прав администратора. Есть и классический режим через VB-Cable.

</td>
<td valign="top">

### 🌐 Каталог звуков
MyInstants, музыка с YouTube, SoundCloud и Spotify, любая ссылка на звук — поиск и добавление, не выходя из программы.

</td>
</tr>
<tr>
<td valign="top">

### ✂ Редактор
Обрезка, вырезание, склейка, громкость отдельных источников в повторе. Отправка в чат одной кнопкой — mp3 сразу в буфер обмена, дальше `Ctrl+V`.

</td>
<td valign="top">

### 🎨 Темы и синхронизация
15 тем и редактор своих. Библиотека, категории и настройки синхронизируются между ПК и ноутбуком через OneDrive или любое облако.

</td>
</tr>
</table>

Полный список — в [руководстве](docs/GUIDE.md).

## 📦 Установка

1. Скачайте **`PulsePad-Setup.exe`** со страницы [последнего релиза](https://github.com/mr-muriel/PulsePad/releases/latest).
2. Запустите и нажмите **«Установить»**.

Права администратора не нужны: программа ставится для текущего пользователя. Установщик сам найдёт библиотеку старой версии и перенесёт звуки и настройки. Новая версия ставится поверх старой, звуки не трогаются. Удаление — «Параметры → Приложения → PulsePad».

> **Нужно:** Windows 10 версии 2004 или новее, либо Windows 11. .NET ставить не надо — он уже внутри.

<details>
<summary>Без установки (портативная версия)</summary>

Скачайте `PulsePad.exe` из релиза, создайте рядом с ним папку `data` и запустите. Звуки и настройки будут лежать в этой папке — удобно для флешки.

</details>

## ⌨ Горячие клавиши

| Действие | По умолчанию |
|---|---|
| Оверлей поверх игры | `Alt+X` |
| Круговое меню (держать) | `Alt+C` |
| Окно повтора | `Ctrl+Alt+R` |
| Быстрый повтор и сразу в эфир | `Ctrl+Alt+F9` |
| Быстрый повтор (только сохранить) | `Ctrl+Alt+F10` |
| Остановить все звуки | `Ctrl+Alt+S` |
| Голос в эфир: вкл / выкл | `Ctrl+Alt+M` |

Всё меняется в настройках, любому звуку можно назначить свою клавишу.

## 🛠 Сборка из исходников

Нужен [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bat
git clone https://github.com/mr-muriel/PulsePad.git
cd PulsePad
build.bat
```

Получится `release\PulsePad-Setup.exe` (установщик) и `dist\PulsePad.exe` (портативная версия). Для отладки — `run-dev.bat` или `PulsePad.csproj` в Visual Studio 2022 / Rider.

Нативные части (`native/`, C++) уже собраны и лежат в `Assets/`. Пересобирать их нужно, только если меняете C++ код: `native/build.sh` (MinGW-w64).

Релиз собирается сам: достаточно запушить тег вида `v4.0.1` — GitHub Actions соберёт установщик и выложит его в Releases.

## 🧩 Как это устроено

```
Звук ПК / приложения / микрофон ──► кольцевые буферы ──► повтор → библиотека
Звуки ──► микшер «эфир» ──► общая память ──► модуль в Discord/игре ──► их микрофон
      └─► микшер «мне»  ──► наушники
```

C# · WPF · [NAudio](https://github.com/naudio/NAudio) · WASAPI process loopback · C++ модуль перехвата микрофона. Подробнее — в [руководстве](docs/GUIDE.md#как-это-устроено).

## 🤝 Участие

Нашли баг или есть идея — [откройте issue](https://github.com/mr-muriel/PulsePad/issues/new/choose). Пулл-реквесты приветствуются, см. [CONTRIBUTING](CONTRIBUTING.md).

## ⚖ Лицензия

[MIT](LICENSE). Пожалуйста, не публикуйте записи чужого голоса без согласия людей.

<div align="center">
<sub>Сделано с ❤ для тех, кто не успевает нажать «запись»</sub>
</div>
