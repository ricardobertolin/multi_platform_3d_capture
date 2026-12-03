# multi_platform_3d_capture

Captura 3D da célula do laboratório por três caminhos diferentes, cada um numa
pasta própria. A ideia é comparar as plataformas na mesma sala e com o mesmo
alvo, então cada pasta carrega o seu próprio hardware, firmware, software de
aquisição e procedimento de instalação.

| Pasta | Plataforma | Estado |
| --- | --- | --- |
| [`espcam/`](espcam/) | malha de ESP32-CAM (OV2640) por Wi-Fi | material migrado, bancada de 4 câmeras gravada e testada |
| [`hololens/`](hololens/) | HoloLens 2, malha e câmera do próprio dispositivo | 5 apps Unity + servidor no PC migrados; HoloScan gera modelo 3D colorido, sem validação métrica |
| [`realsense_ur5/`](realsense_ur5/) | RealSense D435i na ferramenta ou em tripé com UR5 | código de inspeção, gravação e análise migrado; consulte as limitações e os testes no guia |

Comece pelo README de cada pasta para instalação, operação e limitações.
