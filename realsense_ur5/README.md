# realsense_ur5

RealSense D435i observando o UR5. **Pasta ainda vazia.**

O material existe, mas hoje vive em
`Projeto/cobot_testing_app/ur5/recording`, junto com o resto da aplicação do
robô. O que é de câmera ali:

| Arquivo | O que é |
| --- | --- |
| `ver_camera_v2.py` | visualização ao vivo para enquadrar e achar a exposição, não grava |
| `gravar_video_v2.py` | gravação, e a fonte de verdade da configuração da câmera |
| `extrair_frames_v2.py` | extração de quadros dos vídeos |
| `gerar_aruco_a4.py` | folhas de marcadores ArUco para imprimir |
| `verificar_sync.py` | checagem de sincronismo entre vídeo e telemetria do robô |
| `README.md` | documentação da campanha de ensaios |

Configuração em uso nos ensaios: 848x480 a 60 fps, exposição fixa,
infravermelho com o emissor desligado, ArUco `DICT_4X4_50`, timestamp de
hardware. Precisa de USB 3.x, em USB 2.x os 60 fps não se sustentam. A câmera
atende um processo por vez, então o visualizador e o gravador não rodam juntos.

Antes de migrar para cá, decidir o que é da câmera e o que é da aplicação do
robô. Metade desses arquivos fala com o UR5 pela RTDE e não faz sentido fora de
lá.
