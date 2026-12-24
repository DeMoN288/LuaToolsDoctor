# LuaTools Doctor

Диагностика и авто-починка ошибок **LuaTools / OpenSteamTool** в Steam (в т.ч. «НЕИЗВЕСТНАЯ ОШИБКА» и зависшие обновления игр с lua-манифестами).

Автор: **DeMoN288** — https://github.com/DeMoN288/LuaToolsDoctor

## Что делает

1. **Сеть и обходы**
   - системный прокси Windows (`ProxyEnable` / `ProxyServer` / `AutoConfigURL`);
   - активные сетевые адаптеры и TUN/VPN-интерфейсы;
   - запущенные VPN/прокси-процессы (Throne, sing-box, xray, v2ray, clash, wireguard, tgwsproxy, tor и др.);
   - открытые локальные прокси-порты (2080, 1080, 10808, 7890, 9050 и т.д.);
   - **zapret / GoodbyeDPI** (процессы и папки на дисках, в т.ч. `E:\obxod\zapret-*`);
   - VPN/обходные службы в реестре.
2. **LuaTools**
   - версия (`%LOCALAPPDATA%\LuaTools\current\sq.version`);
   - ключ Hubcap из настроек (`%APPDATA%\LuaToolsGui\settings.json`) и проверка его через API: пользователь, срок, дневной лимит.
3. **Steam и lua-файлы**
   - сколько `.lua` в `Steam\config\stplug-in` с закреплённым `setManifestid` и без;
   - какие игры прямо сейчас падают с `Failed to get manifest request code, 'Access Denied'` в текущей сессии `content_log.txt`.
4. **Доступность хостов:** `lua.tools`, `api.steamcmd.net`, `hubcapmanifest.com`, `applist.morrenus.xyz`, `api.github.com`, `raw.githubusercontent.com`, `store.steampowered.com`, `db.lua.tools` — напрямую и через системный прокси.
5. **Вердикт** простым языком: что именно не так (нет сети/прокси, ключ Hubcap, устаревшие lua и т.д.).
6. **Авто-починка** найденных игр:
   - есть рабочий Hubcap-ключ → скачивает свежие `lua + .manifest` с Hubcap, кладёт в `stplug-in` и `depotcache`, бэкапит старые lua и предлагает перезапустить Steam;
   - нет ключа (или Hubcap недоступен) → закрепляет **текущий установленный билд**: берёт манифест из `appmanifest_<id>.acf` (файл уже есть в `depotcache`) и прописывает `setManifestid(...)` в lua. Ошибка уходит без ключа и без скачивания, игра остаётся на текущей версии.
7. Сохраняет отчёт `LuaToolsDoctor-report.txt` рядом с exe (ключ Hubcap в отчёт не попадает — только последние 4 символа).

## Использование

Один файл — `LuaToolsDoctor.exe` (Windows, .NET Framework 4.x, ничего ставить не нужно):

- двойной клик — диагностика + предложит починить найденное;
- `LuaToolsDoctor.exe /nofix` — только диагностика;
- `LuaToolsDoctor.exe /fix` — диагностика + авто-фикс без вопросов;
- `LuaToolsDoctor.exe /pin <appid>` — только закрепить текущий установленный билд для игры.

## Сборка

```
build.bat
```

Компилируется штатным `csc.exe` из .NET Framework (`src\Program.cs`), без внешних зависимостей.

## Лицензия

MIT — см. [LICENSE](LICENSE). Можно свободно изменять, форкать и распространять при условии сохранения уведомления об авторстве и ссылки на оригинал: https://github.com/DeMoN288/LuaToolsDoctor (см. также [NOTICE.md](NOTICE.md)).
