<p align="center"><img src="assets/icons/icon-active-256.png" width="120" alt="Icone do Ghostbuster"></p>

<h1 align="center">Ghostbuster</h1>

<p align="center">
  <b>Toques fantasmas? Aqui nao.</b><br>
  Filtro em modo usuario para touchpads de precisao do Windows que teleportam, congelam ou voam para um canto da tela.
</p>

<p align="center">
  <img alt="Plataforma: Windows 10/11" src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6">
  <img alt="Licenca: MIT" src="https://img.shields.io/badge/license-MIT-green">
  <img alt="Testes: 112 passando" src="https://img.shields.io/badge/tests-112%20passing-brightgreen">
  <img alt=".NET Framework 4.8" src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4">
</p>

**Só Windows 10/11.** Filtro em **modo usuário** para "toques fantasmas" (*phantom touches*, "crazy touch"):
o cursor teleportando, voando para um canto da tela ou congelando por um instante
sem o dedo ter mudado de lugar. Sem driver de kernel, sem `testsigning`, sem nada que
anti-cheat não goste.

Foi feito para um Acer Nitro 5 (AN515-46) cujo touchpad ELAN satura em rajadas, mas a
detecção é genérica: funciona com qualquer touchpad de precisão do Windows (PTP).

## O defeito que originou o projeto

Sob estresse o firmware do touchpad reporta o contato **exatamente nos limites
lógicos** da matriz do sensor:

- `(3235, 2346)`, `(0, 2346)`, `(0, 0)` - os valores máximos/mínimos exatos, não posições reais;
- um único frame assim é um salto de **300-3050 unidades** no sensor (dedo real: ~150 no pior caso);
- o driver converte em **1800-5915 px em 7 ms** (até 515 px/ms), às vezes com alvos
  fora da tela (`y = -1901`, `x = 2190`).

Rajadas de 40-320 ms, dezenas por minuto em uso intenso. É falha elétrica/sensor -
o filtro **mascara o sintoma**, não conserta o hardware.

## Como o filtro decide

Só age quando há atividade PTP recente (relatório HID nos últimos 40 ms), então
**mouse externo passa 100% intacto**. Mesmo com o touchpad ativo, um movimento só é
bloqueado se:

| Regra | Padrão | Por quê |
|---|---|---|
| Alvo fora do monitor | 1920x1080 + margem de 48 px | nenhum dedo pede isso; o Windows aplica e o cursor voa |
| Velocidade | > 60 px/ms | p99 humano medido = 21 px/ms |
| Salto curto | > 500 px em < 50 ms | teleporte com velocidade "baixa" |
| Anomalia do sensor | entrada no trilho + salto > 300 un (ou > 1500 un em qualquer lugar) | a assinatura exata |
| Clique fantasma | até 30 ms após anomalia | evita clique acidental na rajada |

## Independência de resolução e de hardware

- O retângulo da tela vem das **métricas da tela virtual em tempo de execução**, com
  DPI awareness (coordenadas em pixels físicos, multi-monitor e origem negativa inclusive).
- Os limites em pixels são calibrados em **1920x1080** e escalados pela **diagonal da
  tela** (4K = 2x, 7680x4320 limitado a 4x). Janelas de tempo em ms não escalam.
  Desliga com `"scaleThresholdsToScreen": false`.
- O máximo lógico do touchpad é **lido do descritor HID** na inicialização
  (`sensorSrc=hid` no log), não fixo no código. O dispositivo é encontrado como
  *qualquer* coleção PTP (`UsagePage 0x0D / Usage 0x05`), não por caminho fixo.
  Dá para sobrescrever com `sensorMaxX` / `sensorMaxY` no config.

## Compilar

Requer Windows e o compilador do .NET Framework 4.8:

```powershell
.\build.ps1
```

Gera `bin\ghostbuster.exe` (daemon), `bin\ghostbuster-status.exe` (cliente de
controle) e `bin\ghostbuster-tests.exe`. Encerre o daemon antes de recompilar -
o exe em execução fica travado.

## Uso

```powershell
cd C:\Tools\Ghostbuster

.\bin\ghostbuster.exe --active      # inicia já bloqueando
.\bin\ghostbuster.exe --observe     # inicia só medindo (não bloqueia nada)

.\bin\ghostbuster-status.exe status    # contadores em JSON
.\bin\ghostbuster-status.exe active    # liga o bloqueio
.\bin\ghostbuster-status.exe observe   # desliga o bloqueio (bypass)
.\bin\ghostbuster-status.exe reload    # recarrega config.json
.\bin\ghostbuster-status.exe quit      # encerra
```

- **Hotkey global:** `Ctrl+Alt+Shift+F12` alterna ATIVO <-> OBSERVAÇÃO.
- **Bandeja:** ícone de fantasma com badge de estado (verde = bloqueando, âmbar =
  observação); botão direito para *Ativar BLOQUEIO / Mudar para OBSERVAÇÃO*,
  *Abrir log*, *Sair*.
- **Log:** `ghostbuster.log` (uma linha por decisão, com `d=` px e `dt=` ms).
- **Config:** `config.json`, recarregado automaticamente ao salvar.
- **Idioma:** `"language": "auto" | "en" | "pt"` (auto segue o idioma do Windows).

### Campos do config.json

| Campo | Padrão | Efeito |
|---|---|---|
| `enabled` | true | filtro ligado (false = bypass total) |
| `maxVelocityPxPerMs` | 60 | velocidade máxima aceita |
| `maxJumpPx` / `maxJumpWindowMs` | 500 / 50 | salto curto máximo |
| `minDropPx` | 120 | durante anomalia, só descarta picos acima disso |
| `anomalyHoldMs` | 60 | duração da janela de anomalia |
| `sensorJumpUnits` | 300 | salto mínimo para "entrada no trilho" contar |
| `sensorHardJumpUnits` | 1500 | salto impossível em qualquer ponto |
| `ptpActiveWindowMs` | 40 | janela que define "dedo no touchpad" |
| `blockClicksDuringAnomaly` / `clickBlockMs` | true / 30 | proteção de clique fantasma |
| `screenMarginPx` | 48 | tolerância de overshoot nas bordas |
| `sensorMaxX` / `sensorMaxY` | 0 | 0 = automático do HID; sobrescreva só se precisar |
| `scaleThresholdsToScreen` | true | escala os limites de pixel pela diagonal da tela |
| `mode` | observe | modo inicial quando lançado sem `--active/--observe` |
| `language` | auto | `auto`, `en` ou `pt` |

## Autostart no logon (opcional)

```powershell
powershell -ExecutionPolicy Bypass -File .\install-autostart.ps1
powershell -ExecutionPolicy Bypass -File .\uninstall-autostart.ps1
```

## Limites conhecidos

- Só o **cursor do sistema** é filtrado (`WH_MOUSE_LL`). Programas que leem
  **Raw Input** diretamente (alguns jogos) continuam vendo os relatórios crus.
- Durante uma rajada o cursor fica congelado 40-320 ms; ao liberar, ele recupera o
  deslocamento do dedo de uma vez. Em movimento muito rápido isso aparece como um
  "salto" residual de 100-400 px. Eliminar isso exigiria prever a posição do dedo.
- O filtro não corrige o hardware: se a saturação piorar, os limites continuam
  válidos, mas o número de bloqueios sobe junto.

## Testes

`ghostbuster-tests.exe` roda offline: regras do filtro e limites exatos, rastreamento
de dois dedos por contato, janelas de clique, bypass, fuzz de 20 mil movimentos com
invariantes e determinismo, i18n, o gerador de ícone e o replay de uma captura real
(`replay.jsonl`): o maior salto aplicado cai de **5915 px para 229 px** bloqueando
**0,7%** dos eventos. Código de saída 1 se algo falhar.

## Apoio

❤️ Se o Ghostbuster resolveu seus toques fantasmas, uma estrela no repositório já
ajuda muito - e compartilhar com quem tem o mesmo problema ajuda mais.

O projeto é gratuito e vai continuar gratuito. Se quiser contribuir, dá para
[patrocinar o projeto pelo GitHub](https://github.com/sponsors/KelvinKSPS) - sem
obrigação e sem nada atrás de paywall.

## Arquivos

| Arquivo | Papel |
|---|---|
| `bin\ghostbuster.exe` | daemon (hook, HID, bandeja, hotkey, config, pipe) |
| `bin\ghostbuster-status.exe` | cliente de controle/status |
| `bin\ghostbuster-tests.exe` | suite de testes offline + replay da captura real |
| `src\FilterCore.cs` | núcleo puro do filtro (sem Win32) |
| `src\Ghostbuster.cs` | casulo Win32 (hook, decode HID, bandeja, pipe) |
| `src\Lang.cs` | textos de interface pt/en |
| `src\IconFactory.cs` | gerador do ícone da bandeja + montador de ICO |
| `src\Tests.cs` | testes e replay |
| `replay.jsonl` | captura real usada no replay (2909 relatórios HID) |
| `docs\device_info.json` | fatos de hardware/driver da máquina original |
| `tools\` | ferramentas de diagnóstico da investigação (sniffer, probe, decoder) |
