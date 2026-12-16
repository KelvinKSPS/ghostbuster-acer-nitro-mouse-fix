# Relatorio de telemetria do touchpad

Arquivo: `tp_test2.jsonl`  
Eventos: LL(ponteiro)=717  RawInput=717  HIDReports=1323  Fases=3

## Fases detectadas

| fase | inicio (ms) | eventos LL | eventos/s |
|---|---|---|---|
| idle_start | 6.4 | 0 | 0.0 |
| touchpad | 3030.1 | 644 | 214.7 |
| idle_ac | 13015.2 | 73 | 24.3 |

## Movimento por fase (WM_MOUSEMOVE)

| fase | n | \|dx\| p50 | p95 | p99 | max | dist p95 | dist max | vel max (un/ms) | saltos>500 | >2000 |
|---|---|---|---|---|---|---|---|---|---|---|
| idle_start | 0 | - | - | - | - | - | - | - | - | - |
| touchpad | 615 | 3.0 | 30.0 | 45.0 | 1551.0 | 36.7 | 2701.6 | 390.7 | 3 | 1 |
| idle_ac | 70 | 0.0 | 2.0 | 3.0 | 4.0 | 15.0 | 26.2 | 3.7 | 0 | 0 |

## Botoes (LL)

Total de botoes para baixo: 10
- t=6132.9 msg=0x201 pos=(342,113) fl=0
- t=6653.6 msg=0x201 pos=(825,488) fl=0
- t=7219.0 msg=0x201 pos=(1032,181) fl=0
- t=8007.6 msg=0x201 pos=(823,412) fl=0
- t=8575.8 msg=0x201 pos=(1043,462) fl=0
- t=10265.9 msg=0x201 pos=(1522,1039) fl=0
- t=10659.3 msg=0x201 pos=(1522,1039) fl=0
- t=12179.0 msg=0x201 pos=(1547,1057) fl=0
- t=12717.2 msg=0x204 pos=(1547,1057) fl=0
- t=13606.6 msg=0x201 pos=(1533,1048) fl=0

## Raw Input

- dev 0: 717 eventos, dist p95=18.1, max=757.0

## Mapa de calor de posicoes (fase de ociosidade, 8x8)

X: 1525..1545  Y: 924..1048
```
   0   0   0   2  20   0   0   1
   0   0   3   1   0   0   1   0
   0   0   0   0   0   1   0   0
   0   2   0   0   0   0   0   0
   0   4   0   0   2   0   0   0
   0   1   1   1   0   0   0   0
   1   1  13   0   0   0   0   0
   6  10   0   0   0   0   0   0
```

