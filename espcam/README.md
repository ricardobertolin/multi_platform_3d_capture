# espcam

Malha de ESP32-CAM lendo a célula por Wi-Fi. São duas partes independentes:

| Pasta | O que é |
| --- | --- |
| [`monitor/`](monitor/) | firmware das placas, gravador por USB-TTL e aplicativo Windows que lê, valida e testa as câmeras na rede local |
| [`placement/`](placement/) | estudo de onde montar as câmeras no galpão, a partir da malha 3D do laboratório |

Quem precisa **colocar as câmeras no ar** começa em `monitor/`. Quem precisa
decidir **quantas e em que parede** começa em `placement/`.

## O que precisa estar à mão

- ESP32-CAM **AI Thinker**, ESP32 clássico com sensor **OV2640**. O firmware
  deste pacote não serve para ESP32-S3 nem para placas com outra pinagem.
- Fonte regulada de **5 V** por câmera, em bom estado. Uma fonte ruim aparece
  como reinício, brownout ou JPEG incompleto, e não como defeito da placa.
- Conversor USB-TTL com lógica de **3,3 V** (aqui foi usado um HW-597B) e
  jumpers. Só é necessário para gravar e para configurar o Wi-Fi.
- Roteador com rede **Wi-Fi de 2,4 GHz**. As placas não entram em 5 GHz.
- PC com Windows e Python 3.10 ou mais novo, com pip e Tcl/Tk. O PC pode ficar
  no cabo Ethernet do mesmo roteador, não precisa estar no Wi-Fi.

## Caminho do zero

As quatro câmeras da bancada **já estão gravadas e configuradas**. Trocar de
computador não exige regravar nada.

1. `cd espcam/monitor` e rode `instalar.bat` uma vez, em um local gravável. Ele
   cria `.venv` na própria pasta e instala Pillow, esptool e pyserial. Essa
   etapa precisa de internet, o resto é só rede local.
2. Ligue as câmeras nas fontes de 5 V.
3. Rode `iniciar.bat`. Preencha a faixa da rede e clique em **Buscar na rede**,
   ou digite o IP de cada câmera à mão. A lista de endereços desta instalação
   (`config.json`) **não** veio no repositório, use a tabela de inventário
   abaixo ou a busca.
4. **Teste de 30 segundos** grava um relatório JSON em `monitor/relatorios/`.
   É assim que se confirma que a bancada está sã antes de usar.

Para uma **placa nova**, ou depois de trocar de roteador, o procedimento
completo está em **[`monitor/GUIA_GRAVACAO.md`](monitor/GUIA_GRAVACAO.md)**:
ligações do USB-TTL, jumper IO0-GND, gravação verificada por SHA-256,
configuração Wi-Fi pela rede `ESPCAM-SETUP-...`, monitor serial e uma tabela de
sintomas. A foto `monitor/ligacao_camera_detalhe.png` mostra a montagem real dos
fios. Leia a seção 2 antes de energizar: alimentar a câmera por duas origens ao
mesmo tempo é o erro mais fácil de cometer ali.

## Inventário da bancada

Estado em 16/11/2026, quatro placas gravadas:

| Câmera | IP | MAC | Firmware |
| --- | --- | --- | --- |
| 1 | 192.168.100.196 | 08:b6:1f:29:07:7c | 2-qvga-dram |
| 2 | 192.168.100.197 | 08:b6:1f:29:0a:24 | 3-qvga-dram |
| 3 | 192.168.100.198 | 08:b6:1f:29:03:f8 | 3-qvga-dram |
| 4 | 192.168.100.199 | 08:b6:1f:28:fd:e0 | 3-qvga-dram |

Os IPs vêm de DHCP e podem mudar. Vale fazer reserva por MAC no roteador. Para
conferir uma câmera direto no navegador: `http://IP/capture`, `http://IP/status`
e `http://IP/`.

## Limites conhecidos

Estes pontos não são defeitos a corrigir no software, são as condições em que a
bancada foi deixada. Quem continuar o trabalho precisa saber deles.

- **Não é vídeo.** O monitor pede até 2 imagens por segundo de cada câmera e
  decodifica cada JPEG para confirmar que chegou inteiro. Para gravação
  contínua, o caminho é outro.
- **Quatro câmeras simultâneas não foram validadas.** Cada placa passou
  individualmente, e as câmeras 1 e 2 passaram juntas por 30 segundos sem
  falha. Uma das fontes foi identificada como defeituosa, então o teste das
  quatro ao mesmo tempo precisa ser repetido com alimentação confiável. Os
  testes automatizados com mais painéis usam câmeras simuladas e não provam
  nada sobre hardware.
- **O firmware entrega QVGA 320x240**, qualidade 18, XCLK 10 MHz, um buffer em
  DRAM. Esse perfil foi o que resolveu o JPEG incompleto da configuração
  anterior. O estudo de `placement/` foi feito supondo SVGA e UXGA, que é bem
  mais do que isso. A consequência está em
  [`placement/README.md`](placement/README.md#ressalvas), e é a maior pendência
  técnica deste subprojeto.
- **O clareamento é no PC**, depois da captura. Ele corrige sombra, não cria
  detalhe que o sensor não capturou.

## O que fica fora do repositório

A regra é simples: entra o que é código, documentação ou resultado, e fica fora
tudo que um script recria. As regras estão no `.gitignore` da raiz, comentadas
grupo por grupo.

Em `monitor/`: o `.venv` (recrie com `instalar.bat`), o `config.json` com os
endereços desta instalação, as `capturas/`, os `relatorios/` de teste, os logs
de gravação, os backups de firmware e o `firmware/build/` do compilador. Os
binários de firmware **estão** versionados em `monitor/firmware/bin/` com o
`manifest.json`, então dá para gravar uma placa sem Arduino IDE e sem
recompilar.

Em `placement/`: os caches de viewshed `.pkl`, os `.glb` exportados, os mapas de
cobertura `cov_*.npz`, o `web_payload.json` e os renders `view3d_*.png`. Entre
o que foi deixado de fora e o que nunca foi copiado, são uns 215 MB. Ficam
versionados os planos, os resumos do estudo, as figuras em planta e o
visualizador. O detalhe está em
[`placement/README.md`](placement/README.md#o-que-está-e-o-que-não-está-no-repositório).

Origem do material: `C:\Users\ricar\Documentos\_PROJETOS\_espCAM`.
