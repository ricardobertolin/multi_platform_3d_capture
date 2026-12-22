# Configuração comparativa de aquisição – HoloLens 2 × Galaxy S23+ × ESP32-CAM × RealSense D435i

Esta versão amplia [`COMPARATIVE_CAPTURE_CONFIG.md`](COMPARATIVE_CAPTURE_CONFIG.md), que continua valendo e não foi
alterado, para incluir as outras duas plataformas do projeto:

- **HoloLens 2** e **Galaxy S23+:** valores copiados do documento original, sem mudança. O detalhe e as fontes
  estão lá.
- **ESP32-CAM:** configuração *a priori*, ou seja, o firmware que já está gravado e o plano de instalação de
  [`espcam/placement/`](espcam/placement/README.md). A bancada ainda não fez nenhuma captura para fotogrametria.
  Fontes: `espcam/monitor/firmware/DiagnosticoCAM/DiagnosticoCAM.ino`, `espcam/monitor/monitor.py`,
  `espcam/monitor/image_adjustments.py` e `espcam/placement/README.md`.
- **RealSense D435i:** os dois perfis de gravação em tripé que já foram usados e que podem gravar profundidade
  (`--com-profundidade`). Fontes: `realsense_ur5/recording/gravar_video.py` (v1), `gravar_video_v2.py` (v2),
  `README.md` e `ESTADO_EXPERIMENTOS.md` da mesma pasta.
  - **RS v1:** RGB com rolling shutter. É o perfil da sessão de 14/09/2026.
  - **RS v2:** infravermelho esquerdo com global shutter, emissor IR desligado e IMU. É o perfil usado a partir de
    15/09/2026.

  O terceiro uso da câmera, a inspeção com a câmera no punho do UR5 (`inspecao_realsense.py`), só grava cor
  (640×480 a 30 fps, PNG ou MP4) e **não grava profundidade**. Por isso ele aparece só na seção 3.4.

As legendas de status são as do documento original (Planejado, Confirmado, Indisponível, Pendente). Para a ESP32-CAM
e para a RealSense, *Confirmado (código)* quer dizer que o valor está fixado no firmware ou no script. O valor que o
sensor de fato aplicou ainda precisa ser lido na sessão real.

Valores de ficha técnica que o projeto não documentou nem mediu (faixa útil de profundidade, tamanho de pixel,
abertura, campo de visão exato de cada stream) **não** aparecem aqui. Eles estão na seção 5, junto com a forma de
obtê-los.

> **A ressalva principal.** ESP32-CAM e RealSense não foram pensadas para fotogrametria por trajetória como o
> HoloLens e o celular. A ESP32-CAM é uma **malha de câmeras fixas** nas paredes, que vê a sala de poucos pontos e
> de longe. A RealSense em tripé é uma **câmera fixa** que grava vídeo do robô. Nenhuma das duas percorre a
> trajetória do protocolo comum. A seção 3 trata disso.

---

## 1. Visão geral: as cinco configurações lado a lado

| Aspecto | HoloLens 2 (HoloScan) | Galaxy S23+ (Modo Pro) | ESP32-CAM (a priori) | RealSense v1 (RGB) | RealSense v2 (IR) |
|---|---|---|---|---|---|
| Papel na comparação | Fotos ao longo de uma trajetória, com pose medida | Fotos ao longo de uma trajetória | Malha fixa de câmeras na parede | Câmera fixa em tripé | Câmera fixa em tripé |
| Sensor de imagem | Câmera PV (RGB) | Câmera principal 1x | OV2640, lente original | Sensor RGB (rolling shutter) | Imager IR esquerdo (global shutter) |
| Saída de imagem | JPEG por foto | JPEG + DNG | JPEG por requisição HTTP | `video.db3` (rosbag2), BGR8 | `video.db3` (rosbag2), Y8 |
| Resolução | Máxima nativa (pixels pendentes) | 12 MP | **320×240 hoje**; o plano supõe 1600×1200 | 848×480 | 848×480 |
| Taxa | Disparo por movimento | Disparo manual | Até 2 imagens/s por câmera (leitura do monitor) | 60 fps configurados | 60 fps configurados |
| Exposição | Automática e depois travada | Manual | Automática (o firmware não altera) | Fixa em 7,8 ms | Fixa em 7,8 ms (ajustável em ms) |
| Profundidade | Malha espacial do dispositivo (o HoloScan exporta modelo) | Não | Não | Opcional: Z16, 848×480 a 60 fps | Opcional: Z16, 848×480 a 60 fps, **com emissor desligado** |
| Pose da câmera | 6 graus de liberdade por foto | Estimada na fotogrametria | Fixa; posição planejada na malha 3D, não medida | Fixa, não medida | Fixa, não medida; IMU registra vibração |
| Metadados | JSON por sessão e por foto | EXIF | Só nome do arquivo (data e hora do PC) | `meta_video.json` por take | `meta_video.json` por take |
| Intrínsecos | Por foto, do sistema | Estimados | Precisam de calibração | Gravados pelo SDK no `.db3` (extração pendente) | Gravados pelo SDK no `.db3` (extração pendente) |

---

## 2. Tabelas técnicas das plataformas novas

As colunas do HoloLens 2 e do S23+ estão nas tabelas 1.1 a 1.3 do documento original.

### 2.1 Captura e exposição

| Parâmetro | ESP32-CAM | Status | RealSense v1 (RGB) | Status | RealSense v2 (IR) | Status |
|---|---|---|---|---|---|---|
| Módulo / sensor | ESP32-CAM AI Thinker, OV2640, lente original (66° na diagonal, segundo o estudo de posicionamento) | Confirmado (código); ângulo da lente pendente | D435i, sensor RGB | Confirmado (código) | D435i, imager infravermelho esquerdo (índice 1, referência da profundidade) | Confirmado (código) |
| Aplicativo / API | Firmware próprio `3-qvga-dram` (`esp32-camera`), servidor HTTP `/capture`; monitor Python no PC | Confirmado (código) | `gravar_video.py`, `pyrealsense2` | Confirmado (código) | `gravar_video_v2.py`, `pyrealsense2` | Confirmado (código) |
| Método de captura | Uma imagem por requisição HTTP; o monitor pede até 2/s por câmera e o operador salva com "Salvar foto" | Confirmado (código) | Vídeo contínuo gravado em arquivo | Confirmado (código) | Vídeo contínuo gravado em arquivo | Confirmado (código) |
| Simultaneidade entre câmeras | Cada câmera responde à sua requisição, sem disparo comum; 4 câmeras juntas ainda não validadas | Confirmado (código); validação pendente | Câmera única | — | Câmera única | — |
| Resolução | 320×240 (QVGA) no firmware gravado. O plano de instalação supõe 1600×1200 (UXGA), que volta a dar JPEG incompleto com o perfil atual | Confirmado (código) para QVGA; UXGA planejado, sem firmware | 848×480 | Confirmado (código) | 848×480 | Confirmado (código) |
| Proporção | 4:3 | Confirmado (código) | 16:9 aproximado (848:480) | Confirmado (código) | 16:9 aproximado (848:480) | Confirmado (código) |
| Taxa de quadros | Sem vídeo; até 2 imagens/s por câmera no monitor. Em UXGA, o estudo estima 1 a 5 fps | Confirmado (código); fps em UXGA pendente | 60 fps configurados; RGB medido a 45,0 fps com 1297 de 5641 quadros perdidos (mesma cena, 96 s) | Confirmado (sessão) | 60 fps configurados; medido 59,1 fps com 2 de 5694 quadros perdidos | Confirmado (sessão) |
| Obturador | Rolling shutter (OV2640) | Ficha técnica | Rolling shutter | Confirmado (documentação do projeto) | Global shutter | Confirmado (documentação do projeto) |
| Zoom | Não existe | Indisponível | Não existe | Indisponível | Não existe | Indisponível |
| Ganho / ISO | Automático: o firmware não altera o padrão do driver | Confirmado (código); valor aplicado pendente | Exposição automática desligada; o ganho não é definido pelo script e fica no valor que o sensor tinha | Confirmado (código); valor pendente | Igual ao v1 | Confirmado (código); valor pendente |
| Tempo de exposição | Automático, padrão do driver | Confirmado (código); valor pendente | Fixo em 78 × 100 µs = 7,8 ms (`--exposicao`) | Confirmado (código) | Fixo em 7,8 ms por padrão; o operador ajusta com `+`/`-` no `ver_camera_v2.py` e passa em `--exposicao-ms`; o script recusa valor maior que o período do quadro | Confirmado (código); valor por take em `meta_video.json` |
| Foco | Lente de foco fixo; só ajuste mecânico, girando a lente | Indisponível (software) | Foco fixo | Indisponível | Foco fixo | Indisponível |
| Balanço de branco | Automático, padrão do driver | Confirmado (código); valor pendente | Automático desligado; fica no valor que o sensor tinha ao desligar, que não é registrado | Confirmado (código); valor pendente | Não se aplica ao IR. Se gravar `ambos`, o RGB segue como no v1 | Confirmado (código) |
| Flash / iluminação ativa | LED de flash (GPIO 4) desligado | Confirmado (código) | Emissor IR não é alterado pelo script: fica no padrão do dispositivo | Confirmado (código); estado aplicado pendente | **Emissor IR desligado** por padrão (`--emissor` liga); estado gravado em `meta_video.json` | Confirmado (código) |
| Processamento posterior | Opcional no PC: "Clarear imagem" aplica gama 0,75 na luminância e regrava o JPEG | Confirmado (código) | Nenhum | Confirmado (código) | Nenhum | Confirmado (código) |
| IMU | Não existe | Indisponível | Não gravada | Confirmado (código) | Acelerômetro 250 Hz e giroscópio 200 Hz (`--sem-imu` desliga) | Confirmado (código) |

### 2.2 Profundidade (RealSense)

A profundidade é a mesma opção, `--com-profundidade`, nos dois perfis. Nenhuma sessão documentada até 16/09/2026
gravou profundidade.

| Parâmetro | RealSense v1 (RGB) | RealSense v2 (IR) | Status |
|---|---|---|---|
| Stream | `depth`, Z16 (16 bits por pixel) | `depth`, Z16 | Confirmado (código) |
| Resolução e taxa | As mesmas da imagem: 848×480 a 60 fps | As mesmas da imagem: 848×480 a 60 fps | Confirmado (código) |
| Ativação | `--com-profundidade`; desligada por padrão | `--com-profundidade`; desligada por padrão | Confirmado (código) |
| Projetor de padrão (emissor IR) | Não alterado: padrão do dispositivo | **Desligado** por padrão. A profundidade fica só com a textura natural da cena, e superfícies lisas tendem a ficar sem dado. Para profundidade, usar `--emissor` | Confirmado (código); efeito na qualidade pendente |
| Referência geométrica | Imager IR esquerdo, diferente do sensor RGB gravado | Imager IR esquerdo, o mesmo da imagem gravada | Confirmado (código) |
| Alinhamento cor–profundidade | Não feito na gravação (sem `rs.align`); fica para o processamento offline, com os extrínsecos gravados | Não é necessário para a imagem IR, que já está no referencial da profundidade | Confirmado (código) |
| Pós-filtros do SDK (decimação, espacial, temporal, preenchimento) | Nenhum aplicado; o arquivo guarda a profundidade bruta | Nenhum aplicado | Confirmado (código) |
| Preset de profundidade (`visual_preset`) | Não alterado: padrão do dispositivo | Não alterado | Confirmado (código); preset aplicado pendente |
| Escala (metros por unidade) | Não alterada: padrão do dispositivo | Não alterada | Pendente (ler `depth_scale` no `.db3`) |
| Extração | `extrair_frames.py` com `--formato png` (JPG perde a escala) | `extrair_frames_v2.py` com `--formato png` | Confirmado (código) |
| Banda e disco | Não medido com profundidade. Sem ela, RGB ocupa ~3,9 GB/min | Não medido com profundidade. Sem ela, IR ocupa ~1,4 GB/min | Pendente |

### 2.3 Formato de arquivo e cor

| Parâmetro | ESP32-CAM | Status | RealSense v1 / v2 | Status |
|---|---|---|---|---|
| Formato | JPEG direto do sensor, salvo sem alteração. Com o clareamento ligado, o PC regrava em JPEG qualidade 95, 4:4:4 | Confirmado (código) | Rosbag2 (`video.db3`), quadros sem compressão; extração para PNG ou JPG | Confirmado (código) |
| RAW | Não oferecido pelo firmware | Indisponível | O próprio stream é sem compressão (BGR8 no v1, Y8 no v2) | Confirmado (código) |
| Qualidade JPEG | `jpeg_quality = 18` na escala do `esp32-camera` (0 a 63, menor é melhor) | Confirmado (código) | Não se aplica à gravação | — |
| Subamostragem de croma | Definida pelo codificador do sensor | Pendente (ler o cabeçalho) | Não se aplica: v1 grava BGR completo e v2 grava 1 canal | Confirmado (código) |
| Cor | RGB, espaço de cores não declarado | Pendente | v1: BGR8. v2: tons de cinza, infravermelho próximo, sem cor | Confirmado (código) |

**Recomendação para a ESP32-CAM:** deixe "Clarear imagem" **desligado** ao salvar fotos para fotogrametria. A curva
muda a radiometria e regrava o JPEG, então a foto deixa de ser o dado do sensor.

### 2.4 Metadados registrados

| Parâmetro | ESP32-CAM | Status | RealSense v1 | Status | RealSense v2 | Status |
|---|---|---|---|---|---|---|
| Metadados por imagem | Nenhum além do nome `camera_<n>_<AAAAMMDD_HHMMSS_ffffff>.jpg`. O JPEG do sensor provavelmente não tem EXIF | Confirmado (código); EXIF pendente | Os do SDK, dentro do `.db3`; `meta_video.json` por take | Confirmado (código) | Os do SDK, dentro do `.db3`; `meta_video.json` com stream, global shutter, emissor, IMU, timestamp de hardware, fps, resolução, exposição e profundidade | Confirmado (código) |
| Carimbo de tempo | Relógio do PC no momento de salvar, não no da captura | Confirmado (código) | Por quadro no `.db3`. A sessão de 14/09 ficou **sem** timestamp de hardware, porque os metadados do Windows não estavam registrados | Confirmado (sessão) | Por quadro; o script verifica e registra se há timestamp de hardware (`timestamp_hardware`) | Confirmado (código) |
| Pose da câmera | Fixa. A posição e a orientação planejadas (X, Z, yaw, tilt, altura 2,6 m) saem da malha 3D, não foram medidas | Planejado | Tripé fixo, pose não registrada | Indisponível | Tripé fixo, pose não registrada; a IMU detecta vibração ou esbarrão | Indisponível (pose); confirmado (código) (IMU) |
| Sistema de coordenadas | O da malha do laboratório: X para leste, Z para norte, Y para cima, metros; alturas acima da laje (Y = 0,45) | Planejado | Referencial da câmera (SDK) | Confirmado (código) | Referencial da câmera (SDK) | Confirmado (código) |
| Identificação do dispositivo | IP, MAC e versão de firmware no inventário; `/status` informa nome, firmware, resolução, RSSI | Confirmado (código) | Número de série e tipo de USB em `meta_video.json` | Confirmado (código) | Igual ao v1 | Confirmado (código) |

---

## 3. Protocolo comum de aquisição: como se aplica às plataformas novas

O protocolo está na seção 2 do documento original: 80% de sobreposição horizontal, 30 a 50 cm entre capturas, 10 a
15° entre vistas, 1 a 3 m do objeto, três alturas e a mesma trajetória para todos os dispositivos.

### 3.1 ESP32-CAM

- **A trajetória não se aplica.** As câmeras ficam presas na parede. O número de vistas é o número de câmeras, oito
  no plano recomendado, e a distância entre vistas é de metros, não de 30 a 50 cm.
- **A sobreposição vem do posicionamento.** No plano recomendado, só 33,9% do piso é visto por duas câmeras ou mais.
  Fora dessas áreas não há par estéreo para reconstruir.
- **A distância ao objeto passa de 1 a 3 m.** O galpão tem quase 30 m. Em QVGA, a densidade de pixels cai para 63
  px/m ("Observar") a 5,0 m.
- **Altura única:** 2,6 m acima da laje, olhando para baixo, e não as alturas de 0,5, 1,5 e 2 m do protocolo.
- **Possibilidade de aproximar do protocolo:** apontar várias câmeras para um mesmo alvo, a 1 a 3 m, ou usar uma
  câmera na mão. Isso muda o estudo de posicionamento e ainda não foi planejado.
- **Iluminação e cena:** a exposição e o balanço de branco são automáticos e podem variar de foto para foto. Para
  manter a regra de exposição fixa do protocolo, seria preciso fixá-los no firmware, e isso ainda não foi feito.

### 3.2 RealSense v1 e v2 em tripé

- **A trajetória não se aplica.** O tripé fica parado e o que se move é o robô. Para reconstruir a célula seria
  preciso mover a câmera.
- **A exposição já é fixa** em toda a gravação, como pede o protocolo. O balanço de branco do RGB também, mas sem
  registro do valor.
- **A profundidade dá geometria a cada quadro**, sem depender de sobreposição. A fotogrametria não precisa disso.
  Para comparar com as outras plataformas, a profundidade da D435i é uma referência independente, e não uma
  reconstrução por fotos.
- **No v2, a profundidade com o emissor desligado** é mais fraca em superfícies sem textura. Para uma sessão que
  priorize profundidade, grave com `--emissor` e aceite os pontos do projetor na imagem IR.

### 3.3 Distância entre capturas, por plataforma

| Plataforma | Espaçamento entre vistas | Variação angular | Altura |
|---|---|---|---|
| Protocolo comum | 30–50 cm | 10–15° | 0,5 / 1,5 / 2 m |
| HoloLens 2 | 0,20 m ou 12° de giro (automático) | 12° | Altura dos olhos |
| Galaxy S23+ | Pelo operador | Pelo operador | Livre |
| ESP32-CAM | Metros, entre câmeras fixas | Definida pelo yaw do plano | 2,6 m, fixa |
| RealSense em tripé | Nenhum (câmera parada) | Nenhuma | Altura do tripé |
| RealSense no punho do UR5 | Definido pela cúpula gerada no app (48 poses por padrão) | Passo do punho e da base, em graus | Definida pelo robô |

### 3.4 Uma alternativa que se aproxima do protocolo: RealSense no punho do UR5

O app de inspeção (`inspecao_realsense.py`) leva a câmera por uma cúpula de poses e grava fotos PNG ou MP4 de **cor
640×480 a 30 fps**, com os ângulos de junta planejados em `meta.json`. Com a cinemática do UR5, isso daria a pose de
cada foto, de forma parecida com o HoloLens. Mas esse perfil **não grava profundidade** e não fixa exposição nem
balanço de branco. Para entrar na comparação, faltaria acrescentar ao app o stream de profundidade e a exposição
fixa dos perfis v1 e v2.

---

## 4. Diferenças e limitações das quatro plataformas

| Aspecto | HoloLens 2 | Galaxy S23+ | ESP32-CAM | RealSense D435i |
|---|---|---|---|---|
| Controle de exposição | Indireto: automático e depois travado | Direto (Modo Pro) | Nenhum hoje: automático do driver | Direto: tempo fixo; ganho no valor que estava |
| Resolução efetiva | Máxima nativa da câmera PV | 12 MP | 0,077 MP (QVGA); até 1,9 MP (UXGA) se o firmware for alterado | 0,41 MP (848×480) |
| Obturador | Pendente (ficha técnica) | Pendente (ficha técnica) | Rolling shutter | RGB rolling; IR global |
| Formato | JPEG, sem EXIF | JPEG + DNG, com EXIF | JPEG do sensor, sem metadados | Rosbag2 sem compressão |
| Pose | Medida por foto | Estimada | Fixa e planejada, não medida | Fixa, não medida (tripé), ou da cinemática do robô (punho, só cor) |
| Profundidade própria | Malha espacial do dispositivo | Não | Não | Sim, estéreo ativo ou passivo (Z16) |
| Intrínsecos | Por foto, do sistema | Estimados | Calibração com alvo, por câmera | Gravados pelo SDK |
| Sincronização | Uma câmera | Uma câmera | Nenhuma entre câmeras; o relógio é o do PC ao salvar | Timestamp de hardware, se os metadados do Windows estiverem registrados |
| Cobertura | Onde o operador anda | Onde o operador anda | 72,6% do piso com qualquer vista e 33,9% com duas ou mais, no plano recomendado (simulado, malha 2,5D) | Um ponto de vista |
| Maior pendência | Validação métrica | Verificar EXIF/DNG | Firmware em QVGA contra estudo em UXGA; 4 câmeras simultâneas não validadas | Profundidade nunca gravada numa sessão; v2 não foi gravado com profundidade e emissor |

---

## 5. Parâmetros pendentes de verificação experimental (plataformas novas)

Os pendentes do HoloLens 2 e do S23+ estão na seção 4 do documento original.

| Parâmetro | Plataforma | Como obter |
|---|---|---|
| Ganho, exposição e balanço de branco aplicados | ESP32-CAM | Ler os registradores do OV2640 (`sensor_t` em `esp32-camera`) e expor no `/status`; hoje não são informados |
| Fixar exposição e balanço de branco | ESP32-CAM | Desligar AEC/AGC/AWB no firmware e definir valores, testando antes se o JPEG continua completo |
| Resolução viável sem JPEG incompleto | ESP32-CAM | Testar SVGA e UXGA com buffer em PSRAM e fonte confiável; registrar com o teste de 30 s do monitor |
| fps real em UXGA | ESP32-CAM | Teste de 30 s do monitor com a resolução nova |
| Teste simultâneo das 4 câmeras | ESP32-CAM | Repetir o teste de 30 s com as quatro fontes em bom estado |
| EXIF e subamostragem do JPEG | ESP32-CAM | `exiftool` numa foto salva sem clareamento |
| Campo de visão e intrínsecos (K, distorção) | ESP32-CAM | Calibração com tabuleiro, por câmera e na resolução final. A lente original e as grandes angulares do estudo têm distorções muito diferentes |
| Posição real de montagem | ESP32-CAM | Medir em campo X, Z, altura, yaw e tilt de cada câmera e comparar com o plano; o deslocamento entre a malha e a sala não foi medido |
| Intrínsecos e extrínsecos de cada stream | RealSense | Ler os perfis de stream no `.db3` (`pyrealsense2`, `rs.playback`): `get_intrinsics()` e `get_extrinsics_to()` |
| Escala de profundidade e preset aplicado | RealSense | `depth_sensor.get_depth_scale()` e `visual_preset` na reprodução do `.db3` |
| Ganho e balanço de branco aplicados | RealSense v1/v2 | Metadados por quadro (`frame_metadata_value.gain_level`, `white_balance`), com os metadados do Windows registrados |
| Estado do emissor IR no v1 | RealSense v1 | `get_option(rs.option.emitter_enabled)`; o v1 não registra |
| Qualidade da profundidade com e sem emissor | RealSense v2 | Duas gravações curtas da mesma cena, com e sem `--emissor`, e comparação da fração de pixels válidos |
| Banda e quadros perdidos com profundidade | RealSense v1/v2 | Teste de 5 s com `--com-profundidade`; conferir `fps_medido` e o tamanho do `.db3` |
| Faixa útil de profundidade e erro por distância | RealSense | Ficha técnica da Intel, citada como fonte, e medição contra um alvo plano em distâncias conhecidas |
| Especificações físicas (sensor, abertura, tamanho de pixel) | ESP32-CAM e RealSense | Fichas técnicas do OV2640 e da D435i, citadas como fonte |
| Condição de iluminação | Todas | Registro manual no dia (luxímetro, se disponível). A RealSense IR também depende da luz infravermelha ambiente |
