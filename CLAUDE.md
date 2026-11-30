# Home Automation

@AGENTS.md
@docs/AI_HANDOFF.md

Use `/memory` to verify both imports in a Claude Code session started at the repository root.

## Резултати от задачите

- В края на всяка задача, преди commit-а, запиши финалното резюме в `prompt-results/<име на промпт файла без разширението>-result.md`. Промпт файловете са в `docs/prompts/` (`NNNN-кратко-име.md`), например `docs/prompts/0073-ewelink-redesign-confirmation-alert-flapping.md` → `prompt-results/0073-ewelink-redesign-confirmation-alert-flapping-result.md`.
- Ако задачата е дошла като поставен текст без промпт файл, запиши промпта като нов файл в `docs/prompts/` със следващия свободен номер и кратко име (и ред в `docs/prompts/README.md`), после резултата със същото име + `-result`.
- Съдържание на резултата: заглавие; дата и час (местно време, Europe/Sofia); инструмент („Claude Code“); commit hash(ове); статус (завършено / частично / неуспешно); резюмето: какво е направено, променени файлове, какво остава отворено, команди за ръчно пускане (например миграции).
- Ако файлът вече съществува (задачата е пускана пак), не го презаписвай: добави нов раздел най-отдолу с датата.
- Никакви секрети в резултатите: токени, пароли, ключове, connection strings.
- Файлът с резултата влиза в commit-а на задачата. Ако hash-ът е известен чак след commit-а, запиши „този commit“ или го допиши в следващия commit на същата задача.
