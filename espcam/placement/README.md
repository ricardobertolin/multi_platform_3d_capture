# placement

Onde montar as ESP32-CAM no galpão do LAS8 e o que se ganha com cada escolha.
O estudo roda sobre a malha 3D do laboratório, não sobre medição em campo.

Entrada: `las8_new.glb`, de
`Projeto/PPGEPS_digital_twin_ai/inputs/2.mesh/las8_new.glb`. O caminho está fixo
no topo de `lab_grid.py` e é a primeira coisa a ajustar em outra máquina. O GLB
não foi copiado para cá, tem 50 MB.

## Como o cálculo funciona

A sala vira um mapa de alturas 2,5D de células de 0,10 m. De cada ponto
candidato de montagem o código lança raios em 360 graus e aplica o algoritmo
clássico de ângulo de horizonte contra esse mapa. Um alvo a distância `s` no
plano do alvo é visível quando nenhum obstáculo no caminho sobe acima da linha
de visada:

```
max_{u<s} (obst(u) - h_cam)/u  <  (h_target - h_cam)/s
```

Isso é caro e depende só da posição, então é calculado uma vez por candidato e
reaproveitado em todas as orientações. Yaw, tilt e campo de visão entram depois,
como recortes desse resultado.

Qualidade de imagem é medida em pixels por metro de cena, com os limiares DORI
da EN 62676-4: Identificar 250, Reconhecer 125, Observar 63, Detectar 25 px/m.
Para uma lente de campo horizontal `hfov` e largura `hpix`, a densidade a
distância `d` é `k/d`, com `k = hpix / (2 tan(hfov/2))`.

| Perfil | k (px·m) | Identificar | Reconhecer | Observar |
| --- | --- | --- | --- | --- |
| stock 66° diag. @ UXGA 1600 | 1570 | 6,3 m | 12,6 m | 24,9 m |
| stock @ SVGA 800 | 785 | 3,1 m | 6,3 m | 12,5 m |
| wide 120° @ UXGA | 671 | 2,7 m | 5,4 m | 10,7 m |
| wide 120° @ SVGA | 336 | 1,3 m | 2,7 m | 5,3 m |
| wide 160° @ UXGA | 291 | 1,2 m | 2,3 m | 4,6 m |
| stock @ QVGA 320 (o que o firmware entrega hoje) | 314 | 1,3 m | 2,5 m | 5,0 m |

UXGA no OV2640 de uma ESP32-CAM sai a algo entre 1 e 5 fps, então essas linhas
valem como foto periódica, não como vídeo. SVGA é o que sustenta stream MJPEG.

## Referencial

Tudo em metros, no mesmo referencial do GLB: **X para leste, Z para norte, Y
para cima**. A grade cobre de `x0 = -12,76` por 28,7 m e de `z0 = -9,15` por
20,4 m, em células de 0,10 m. A laje do piso está em `Y = 0,45` (`datum`), e as
alturas de câmera e de alvo nos planos são **acima da laje**, não em Y absoluto.

- `h_cam` = altura de montagem, padrão do estudo 2,6 m.
- `h_target` = 1,20 m, altura de tronco de uma pessoa em pé.
- `yaw` = graus, **0 aponta para +X (leste), crescendo no anti-horário**.
- `tilt` = graus abaixo da horizontal.

Áreas de referência: 494,4 m² dentro das paredes, dos quais **359,4 m² de piso
pisável**. Todos os percentuais abaixo são sobre esses 359,4 m².

## Resultados

Oito câmeras a 2,6 m, lente stock em UXGA:

| Arranjo | Qualquer vista | Observar | Reconhecer | Identificar | 2+ câmeras |
| --- | --- | --- | --- | --- | --- |
| 4 cantos + 4 meios de parede (`fixed_layout.py`) | 72,6% | 69,5% | 59,5% | 26,7% | 33,9% |
| posições otimizadas no anel de parede (`place.py`) | 81,0% | 80,8% | 62,5% | 26,4% | 26,8% |

O arranjo simétrico é mais fácil de instalar e de explicar, e custa cerca de 8
pontos percentuais de piso coberto. O otimizado cobre mais, com posições que não
caem em lugar bonito nenhum.

Cobertura contra número de câmeras, posições otimizadas, mesma lente e altura
(`howmany.py`):

| N | 2 | 4 | 6 | 8 | 12 | 16 | 20 | 24 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| qualquer vista | 48,9% | 67,4% | 76,4% | 81,1% | 87,4% | 92,1% | 94,3% | 95,6% |
| Reconhecer | 24,4% | 42,7% | 52,7% | 62,5% | 69,2% | 75,0% | 82,1% | 84,5% |

O retorno cai rápido depois de 8. Passar de 90% exige 14 câmeras ou mais.

Sobre lente e altura (`sweep.py`, resultados em `sweep.json`): as lentes grandes
angulares compram área e sobreposição, e pagam em densidade de pixels. A 2,6 m,
a wide 120° em UXGA chega a 85% de piso visto contra 81% da stock, mas o
Reconhecer desaba de 62,5% para 33,8%. Subir a montagem de 2,6 para 6,0 m não
melhora quase nada em área e piora o Reconhecer em todos os perfis. Para o que
interessa aqui, **lente stock, montagem baixa, resolução alta**.

## Plano recomendado

`plan_stock_uxga_fixed8_h2.6.json`, oito câmeras a **2,6 m acima da laje**,
lente stock, plano de alvo em 1,20 m. Posições ideais que caíam dentro de
armário foram deslocadas para a célula montável mais próxima com visada útil, e
é por isso que o canto SE aparece em `z = -6,60` e não junto à parede sul.

| Posição | X (m) | Z (m) | Yaw (°) | Tilt (°) |
| --- | --- | --- | --- | --- |
| canto SO | -9,61 | -8,50 | 20,0 | 16,0 |
| parede S | 2,39 | -8,80 | 25,0 | 26,0 |
| canto SE | 13,99 | -6,60 | 160,0 | 22,0 |
| parede L | 13,99 | -0,60 | 207,5 | 30,0 |
| canto NE | 13,69 | 8,80 | 205,0 | 6,0 |
| parede N | -0,51 | 8,40 | 245,0 | 2,0 |
| canto NO | -11,21 | 8,30 | 335,0 | 2,0 |
| parede O | -9,41 | 2,40 | 295,0 | 20,0 |

Para levar isso ao campo, marque no piso o ponto (X, Z) de cada câmera, suba o
suporte a 2,6 m, gire até o yaw da tabela contando a partir do leste no sentido
anti-horário e incline o tilt para baixo. Os tilts de 2° das paredes N e NO
significam câmera praticamente na horizontal, olhando longe. Confira o
enquadramento na própria imagem do monitor antes de apertar o suporte.

As figuras `coverage_*.png` mostram esse plano e os alternativos em planta.
`las8_coverage.html` é um visualizador WebGL autocontido, abre no navegador sem
servidor e sem internet.

## Scripts

Ordem de execução. Tudo roda com o diretório de trabalho aqui dentro, e tudo
escreve na pasta atual.

| Script | O que faz |
| --- | --- |
| `lab_grid.py` | lê o GLB e escreve `grid.npz`: mapa de alturas, envelope interno e piso pisável |
| `place.py` | escolhe N posições no anel de parede por ganho guloso mais refino por descida coordenada. Gera `plan_<tag>.json` e `cov_<tag>.npz`, e cacheia `viewsheds_h<h>.pkl` |
| `fixed_layout.py` | fixa 4 cantos e 4 meios de parede e otimiza só yaw e tilt, com vários reinícios |
| `freeplace.py` | limite superior: posições livres em toda a sala, não só nas paredes |
| `howmany.py` | varre o número de câmeras e escreve a curva `howmany_*.json` |
| `sweep.py` | varre altura de montagem contra lente, escreve `sweep.json` |
| `gaps.py` | lista os pontos cegos por tamanho e posição, e separa os que são frestas estreitas demais para alguém ficar em pé |
| `verify.py` | confere o veredito da grade 2,5D contra traçado real de raios na malha, em pares câmera/alvo sorteados |
| `plot_cover.py` | figura em planta com plano, obstáculos e mapa de qualidade |
| `prep_web.py`, `build_viewer.py` | empacotam geometria, cobertura e planos em `web_payload.json` e montam `las8_coverage.html` |
| `export3d.py`, `render3d.py` | GLB com cobertura e frusta das câmeras, e renders PNG |
| `shot.py`, `shot2.py`, `shot3.py` | capturas de tela do visualizador via Playwright, usadas para gerar as figuras |

Dependências em `requirements.txt`. `plot_plan.py` é uma figura de depuração da
grade e está desatualizada: ela procura a chave `inside` em `grid.npz`, que o
`lab_grid.py` atual grava como `envelope`.

## O que está e o que não está no repositório

Fica versionado o que é entrada compacta ou resultado de leitura humana:
`grid.npz` (41 KB, e é ele que dispensa o GLB de 50 MB), os planos
`plan_*.json`, os resumos `sweep.json`, `howmany_*.json` e `fixed8_*.json`, as
figuras em planta `coverage_*.png` e o visualizador `las8_coverage.html`.

Fica fora o que qualquer script recria a partir disso: os caches de viewshed
`viewsheds_*.pkl` (uns 96 MB), os GLB exportados (uns 121 MB), os mapas de
cobertura `cov_*.npz`, o `web_payload.json` e os renders `view3d_*.png`. As
regras estão no `.gitignore` da raiz.

Consequência prática: `plot_cover.py`, `gaps.py` e `prep_web.py` leem
`cov_*.npz` e só funcionam depois de rodar `fixed_layout.py` ou `place.py` de
novo. O `las8_coverage.html` versionado já traz o payload embutido, então ele
abre sem nada disso.

## Regenerar

Sem os `.pkl`, o primeiro `place.py` de cada altura reconstrói os viewsheds, o
que leva minutos. O passo `lab_grid.py` só é necessário se `grid.npz` mudar, e
aí é preciso ajustar o caminho do GLB no topo do arquivo.

```powershell
python -m pip install -r requirements.txt
python lab_grid.py                         # grid.npz, exige o GLB
python fixed_layout.py stock_uxga 2.6      # plano recomendado + cov_*.npz
python place.py stock_uxga 2.6             # alternativa otimizada
python howmany.py stock_uxga 2.6           # curva de N
python verify.py stock_uxga_fixed8_h2.6 400
python plot_cover.py stock_uxga_fixed8_h2.6                 # coverage_*.png
python prep_web.py stock_uxga_fixed8_h2.6=Simetrico stock_uxga_h2.6=Otimizado
python build_viewer.py                                      # las8_coverage.html
python render3d.py stock_uxga_fixed8_h2.6                   # view3d_*.png, exige o GLB
```

## Ressalvas

- **O modelo é 2,5D.** Obstáculos são um mapa de alturas, não geometria real,
  então uma mesa vira um bloco maciço até o tampo e nada passa por baixo dela.
  Use `verify.py` para medir o erro: ele compara o veredito da grade com
  interseção real na malha e separa os casos otimistas dos pessimistas.
- **A resolução suposta não é a que está gravada.** O estudo foi feito para
  SVGA e UXGA. O firmware validado entrega QVGA 320x240, onde Reconhecer cai
  para 2,5 m e Observar para 5,0 m. Num galpão de quase 30 m isso muda a
  conclusão por completo. Ou se sobe a resolução no firmware, e aí volta o
  problema de JPEG incompleto que o perfil QVGA resolveu, ou o estudo precisa
  ser relido com `k = 314`.
- **Nada aqui foi medido em campo.** Posição, yaw e tilt saem da malha. O
  deslocamento entre a malha e a sala real não foi quantificado.
- A métrica de alvo é o plano de tronco a 1,20 m. Para alvo no chão, como peça
  sobre a mesa ou marcador ArUco no piso, `h_target` precisa mudar e o estudo
  inteiro muda com ele.
