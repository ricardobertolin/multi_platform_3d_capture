# hololens

Captura e uso da sala pela **HoloLens 2**: cinco aplicativos Unity que rodam no
óculos e um servidor Python que roda no PC da mesma rede. O que interessa para
a captura 3D é o **HoloScan** (malha do Spatial Mapping + fotos com pose →
modelo 3D colorido no PC). Os outros apps usam a mesma base (MRTK, voz, mãos,
servidor) e ficam aqui porque compartilham código, build e lições aprendidas.

| Pasta | O que é | Precisa do PC? |
| --- | --- | --- |
| [`HoloScan/`](HoloScan/) | **scanner da sala**: anda pela sala, cobertura em verde/vermelho, o PC monta `model.glb`/`model.ply` + fotos + `poses.json` | sim (`/scan`) |
| [`VoiceServer/`](VoiceServer/) | servidor no PC (porta 8765): Whisper (voz → texto), Claude, montagem do modelo do HoloScan, visualizador web | — |
| [`HoloRoom/`](HoloRoom/) | móveis em tamanho real na sala real (Scene Understanding: paredes, piso, teto) | sim (`/audio`) |
| [`HoloVision/`](HoloVision/) | identifica objetos reais: olhar + foto + Claude Vision, rótulos ancorados | sim (`/vision`) |
| [`HoloShapes/`](HoloShapes/) | playground de formas: comandos de voz, menu de mão, colisões, assistente | sim (`/audio`) |
| [`HoloPlay/`](HoloPlay/) | jogos só no óculos: xadrez, piano, arco e flecha nas paredes reais, olhar | não |

Cada pasta tem o seu README em inglês com instalação do zero, comandos e
solução de problemas. Este arquivo é o mapa geral; comece por ele e depois vá
para o README do app que vai usar.

## O que o hardware entrega (como foi usado aqui)

- **Malha da sala** (Spatial Mapping, MRTK, nível de detalhe *Fine*): geometria
  com poucos centímetros de detalhe. Móveis ficam "arredondados" e objetos finos
  somem. Unidade em metros.
- **Câmera RGB** (PhotoCapture do Unity): o HoloScan usa a maior resolução
  suportada e envia as fotos com até **1280 px** de largura (`ScanCamera.targetWidth`),
  sem hologramas. Foto automática quando você se moveu/virou o bastante e a
  cabeça está parada, ou por comando de voz.
- **Pose de cada foto**: matriz `camera_to_world` e `projection` (4×4) da
  própria foto; se faltar, cai para a pose da cabeça com ~64° de FOV.
- **Planos da sala** (Scene Understanding via OpenXR), usados no HoloRoom.

Não foram medidas taxas de quadros, precisão absoluta da malha nem deriva da
pose. Ver "O que não foi validado".

## Referencial dos dados (para casar com as outras plataformas)

- Origem e eixos: **referencial do mundo do Unity na sessão do app**, que nasce
  onde o óculos estava quando o app abriu. Não há âncora compartilhada nem
  calibração com o referencial do laboratório: cada scan tem a sua origem.
- No Unity o sistema é **mão esquerda, Y para cima**, metros. `poses.json` e
  `mesh_raw.npz` ficam nesse sistema (matrizes salvas em ordem *row-major*).
- `model.glb` e `model.ply` são convertidos para **mão direita, Y para cima**
  invertendo Z (e a ordem dos triângulos), que é o que glTF/Blender/MeshLab
  esperam.
- Para alinhar com espcam/RealSense é preciso registrar a malha depois
  (ex.: ICP no CloudCompare contra a malha do laboratório).

## O que precisa estar à mão

- **HoloLens 2** com *Developer Mode* e *Device Portal* ligados
  (Configurações > Atualização e Segurança > Para desenvolvedores). Na primeira
  abertura do Device Portal você cria usuário/senha; o `build_deploy.ps1` pede
  uma vez e guarda criptografado (DPAPI) em `%LOCALAPPDATA%\HoloVoiceServer\`.
- **PC Windows 10/11** na **mesma rede** do óculos (o cabo USB-C só serve para instalar).
- **Unity Hub + Unity 2022.3.62f3** com *Universal Windows Platform Build Support*.
- **Visual Studio 2022/2026** com *Universal Windows Platform development*,
  *Desktop development with C++*, *MSVC v143 ARM64* e *Windows 11 SDK 10.0.22621.0*.
- Para os apps com assistente/visão: uma **chave da API da Anthropic**
  (o HoloScan e o HoloPlay não chamam o Claude).

Versões fixadas (essa combinação quebra fácil entre versões):
Unity 2022.3.62f3 · MRTK 2.8.3 · Mixed Reality OpenXR 1.11.2 · IL2CPP ·
UWP ARM64 · Windows SDK 10.0.22621. Os pacotes Unity são restaurados sozinhos
a partir de `Packages/manifest.json` na primeira abertura.

## Caminho do zero até o modelo 3D (HoloScan)

1. **Servidor no PC** (uma vez por PC):
   ```powershell
   cd hololens\VoiceServer
   powershell -ExecutionPolicy Bypass -File .\setup_server.ps1
   ```
   Instala Python 3.12 se faltar, cria `.venv`, instala `requirements.txt`,
   baixa o modelo Whisper, guarda a chave criptografada e abre a porta 8765 no
   firewall. Depois, sempre: `.\start_server.ps1` (deixe a janela aberta).
2. **Build e instalação do app** (Unity fechado, óculos no USB ou pelo IP Wi-Fi):
   ```powershell
   cd hololens\HoloScan
   powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1                 # USB
   powershell -ExecutionPolicy Bypass -File .\build_deploy.ps1 -Device <IP>    # Wi-Fi
   ```
   O script grava o IP deste PC na cena (`serverUrl`), cria o certificado de
   teste se faltar, compila (Unity + MSBuild) e instala como **atualização**.
   O primeiro build de um clone novo demora (importação + IL2CPP).
3. **Abra o app você mesmo, com o óculos na cabeça**, e aceite microfone e
   câmera. Não abra remotamente logo após instalar: o pedido de permissão
   aparece sem ninguém para responder e vira "negado".
4. Diga **"start scan"**, ande devagar olhando paredes, piso, teto e móveis
   (verde = já fotografado, vermelho = falta). Diga **"finish scan"**.
5. O resultado fica em `hololens/VoiceServer/scans/<data>/`: `model.glb`,
   `model.ply`, `photos/*.jpg`, `poses.json`, `mesh_raw.npz`. Para ver no
   navegador: `VoiceServer\view_scans.ps1` (abre `http://localhost:8765/viewer`).
   Para remontar um scan antigo com o pipeline atual:
   `.venv\Scripts\python.exe scan.py rebuild <nome do scan>`.

Os demais apps seguem os passos 1–3 trocando a pasta. Ver a tela do óculos no
PC: `VoiceServer\tools\watch_hololens.ps1`.

## O que não veio no repositório (e por quê)

Tudo isso é gerado de novo pelo Unity, pelos scripts ou durante o uso:

- `Library/`, `Temp/`, `Build/`, `Logs/`, `UserSettings/`, `*.csproj`, `*.sln`
  de cada app Unity (o Unity recria ao abrir; o build recria `Build/`);
- `Assets/WSATestCertificate.pfx` (certificado que assina pacotes aceitos pelo
  seu óculos; o `build_deploy.ps1` cria um novo se faltar);
- `VoiceServer/.venv/`, `__pycache__/` (o `setup_server.ps1` recria);
- `VoiceServer/scans/` (scans feitos, com fotos da sala), `vision_images/` e
  `vision_memory.json` (dados privados do HoloVision).

O `serverUrl` que aparece nas cenas e scripts é o IP do PC onde foi feito o
último build; o `build_deploy.ps1` sobrescreve com o do seu PC (ou use
`-ServerUrl http://x.x.x.x:8765`).

## Chave da API (importante)

**Nunca** defina `ANTHROPIC_API_KEY` global (setx / variável de usuário): o
Claude Code lê essa variável e passa a cobrar créditos de API em vez da
assinatura. A chave do servidor fica criptografada em
`%LOCALAPPDATA%\HoloVoiceServer\anthropic_key.dat` e o `start_server.ps1` a
entrega só ao processo do servidor como `HOLOVOICE_API_KEY`. Para trocar:
`setup_server.ps1 -KeyOnly`.

## Lições aprendidas (HoloLens 2 + Unity 2022 + OpenXR)

- O `Microphone` do Unity não entrega amostras na HoloLens 2 → `NativeMicRecorder`
  usa WinRT AudioGraph (`ENABLE_WINMD_SUPPORT`, `allowUnsafeCode`).
- Pausar o reconhecimento de frases (`PhraseRecognitionSystem.Shutdown`) enquanto grava, e religar depois.
- O reconhecimento de voz do óculos não tem português: palavras-chave fixas são
  em inglês; português passa por "assistant" → servidor (Whisper + Claude).
- Instalar sempre como **atualização** (versão incrementada) para manter as permissões.
- O Unity não sobrescreve um `Build/<App>` existente → `BuildUwpArm64` apaga e
  incrementa `PlayerSettings.WSA.packageVersion` a cada build.
- Qualidade "Ultra" em Windows Store Apps pesa muito → usar Very Low.
- Perfis do MRTK dentro dos pacotes são somente leitura → cópias em `Assets/Profiles`.
  Há vários observadores de malha; mudar `DisplayOption` em **todos**.
- PhotoCapture sai preta até a permissão da câmera ser concedida.
- Preto é transparente no display da HoloLens: usar cores escuras, não preto.
- Os objetos da cena são criados por `HoloLensProjectSetup.UpdateSceneComponents`
  (menu **HoloLens2** no Unity): prefira mudar esse método a editar a cena à mão.
- Unity Hub da Microsoft Store (MSIX): o modo batch não acha a licença → copiar
  `%LOCALAPPDATA%\Packages\UnityTechnologies.UnityHub_*\LocalCache\Local\Unity\licenses\*`
  para `%LOCALAPPDATA%\Unity\licenses\`.
- Log do app no óculos: Device Portal → LocalAppData\<pacote>\TempState\UnityPlayer.log.
  No PC, o servidor imprime cada requisição (`<- POST ...`); no óculos o painel
  de debug mostra `PC: ok / UNREACHABLE`.
- `Welcome.cs`, `DebugPanel.cs` e o menu de pulso são cópias iguais em todos os
  apps: mudou num, copie para os outros.

Os arquivos `CLAUDE.md` de cada pasta são notas curtas para agentes de código
(Claude Code) com os mesmos pontos.

## O que não foi validado

- Precisão métrica da malha do HoloScan contra uma referência (trena, outra plataforma).
- Registro do scan no referencial do laboratório ou das outras duas plataformas.
- Repetibilidade entre scans da mesma sala e deriva da pose em salas grandes.
- Cores por vértice apenas (sem textura); qualidade depende da iluminação e da cobertura.
