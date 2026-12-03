# Gravar e configurar ESP32-CAM em outro computador

Este guia usa Windows, conversor USB–TTL HW-597B e **ESP32-CAM AI Thinker com ESP32 clássico e câmera OV2640**. O firmware incluído não serve para ESP32-S3 nem para placas com outra pinagem. Prepare **uma câmera por vez**. As quatro câmeras atuais já estão programadas: mudar de computador não exige regravar as placas.

## 1. Copiar e instalar no novo PC

1. Copie `monitor_esp32cam.zip` para o novo PC e extraia a pasta inteira em um local gravável, por exemplo `C:\ESP32CAM`. Não execute de dentro do ZIP.
2. Instale [Python para Windows](https://www.python.org/downloads/windows/) versão 3.10 ou posterior, incluindo **pip**, **Tcl/Tk** e **Add Python to PATH**. Abra um novo terminal depois da instalação.
3. Execute `instalar.bat`. Ele cria `.venv` dentro desta pasta e instala Pillow, esptool 5.x e pyserial. A instalação inicial requer internet; o monitor depois usa somente a rede local. Não copie uma `.venv` de outro computador: execute o instalador nele.
4. Conecte o TTL ao USB e veja **Gerenciador de Dispositivos → Portas (COM e LPT)**. Anote a COM que aparece ao conectar. `COM18` era a deste PC; em outro poderá ser `COM5`, por exemplo. Se o conversor usar CH340/CH341 e não aparecer, use o [driver oficial WCH](https://www.wch-ic.com/downloads/CH341SER_EXE.html).

Não é necessário instalar Arduino IDE para gravar os binários prontos deste pacote. Não há senha do seu roteador nos arquivos: ela é salva separadamente em cada câmera.

Alternativa manual à instalação, no PowerShell aberto na pasta extraída:

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r requirements.txt -r requirements-gravacao.txt
```

Os comandos seguintes partem da **raiz da pasta extraída**, onde estão `monitor.py` e `iniciar.bat`. Não precisam ativar a venv. Substitua `COM5` pela porta real.

## 2. Ligações para gravação

Desconecte a alimentação da câmera e o USB antes de montar ou alterar os fios. Use uma fonte regulada de **5 V** em boas condições para a câmera e **lógica UART de 3,3 V** no TTL.

| Origem | Destino na ESP32-CAM | Função |
| --- | --- | --- |
| Fonte externa +5 V | **5V** | Alimentação da câmera |
| Fonte externa negativo | **GND** | Alimentação da câmera |
| TTL **GND** | **GND** | Referência comum da comunicação |
| TTL **TXD** | **U0R / RX** | Dados do PC para a câmera |
| TTL **RXD** | **U0T / TX** | Dados da câmera para o PC |
| Câmera **IO0** | Câmera **GND** | Jumper temporário do modo de gravação |

**Deixe VCC, 5V e 3V3 do TTL sem ligação à câmera quando ela estiver alimentada pela fonte externa.** Assim a câmera recebe energia de apenas uma origem. Não alimente a câmera pelo pino 3V3 do conversor. Não una as saídas de 5 V de fontes diferentes no mesmo divisor.

No HW-597B mostrado nesta montagem, usamos o jumper seletor entre **VCC e 3V3**. Confira as inscrições da sua placa: variantes de adaptadores podem selecionar apenas a saída VCC, sem alterar o nível de TXD. A UART da ESP32 requer sinais de 3,3 V; se o nível do conversor for desconhecido, confirme a especificação ou meça TXD em repouso antes de conectá-lo. Este jumper do TTL é diferente do jumper **IO0–GND na câmera**.

Depois de conferir os fios, conecte o USB e alimente a câmera. Com IO0 ainda ligado ao GND, pressione e solte **RESET uma vez**. Ela deve permanecer aguardando gravação; não fique apertando RESET durante a transferência.

## 3. Identificar e gravar

Feche qualquer monitor serial ou Arduino Serial Monitor antes de gravar: só um programa pode usar a COM por vez.

Para listar as portas, sem gravar:

```powershell
.\.venv\Scripts\python.exe -X utf8 firmware\gravar.py
```

Para testar a comunicação, sem substituir o firmware:

```powershell
.\.venv\Scripts\python.exe -X utf8 firmware\gravar.py --port COM5 --diagnose
```

A identificação deve mostrar uma ESP32. Se o diagnóstico falhar, corrija a conexão antes de tentar gravar. Ele não liga nem valida o sensor de imagem.

Para a **primeira gravação** de uma placa:

```powershell
.\.venv\Scripts\python.exe -X utf8 firmware\gravar.py --port COM5 --board ai-thinker --flash
```

Ou dê dois cliques em **`firmware\gravar.bat`**, informe a COM e siga as instruções. Ele faz a gravação completa. Espere a mensagem de gravação concluída e verificada e código de saída **0**. Logs de sucesso e falha ficam em `firmware\logs\`.

O gravador verifica SHA-256 do binário e do código-fonte contra `firmware\bin\manifest.json`. Leve a pasta inteira, incluindo `bin` e `DiagnosticoCAM`. Se os hashes não conferirem, recopie o pacote original ou recompile; não altere o manifesto para contornar a verificação.

### Depois da gravação

1. Desligue a alimentação e desconecte o USB.
2. **Remova o jumper IO0–GND da câmera.**
3. Religue a câmera para executar o programa. Se o TTL continuar conectado para acompanhar logs, mantenha TX/RX/GND como na tabela, com VCC do TTL desconectado.
4. Faça a configuração Wi-Fi abaixo. Depois desligue novamente para retirar o TTL e volte a alimentar somente pela fonte. O TTL não é necessário no uso normal.

### Atualizar somente a aplicação de uma câmera deste projeto

Se a câmera **já tem a tabela de partições Huge APP deste projeto**, é possível preservar a configuração Wi-Fi:

```powershell
.\.venv\Scripts\python.exe -X utf8 firmware\gravar.py --port COM5 --board ai-thinker --flash --app-only
```

Os passos físicos de IO0 e RESET são os mesmos. Para placa nova ou com firmware/partições desconhecidos, use a gravação completa e configure o Wi-Fi novamente. A imagem completa inclui a região da NVS, portanto trate a gravação completa como perda das credenciais antigas.

### esptool diretamente, sem o nosso gravador

Esta é a alternativa manual para o binário **completo** fornecido. Ela pula as verificações do nosso script; confira o manifesto antes. Coloque a placa em modo de gravação como descrito acima:

```powershell
.\.venv\Scripts\python.exe -m esptool --chip esp32 --port COM5 --baud 115200 --before no-reset --after no-reset write-flash --flash-mode dio --flash-freq 40m --flash-size 4MB 0x0 firmware\bin\DiagnosticoCAM_completo.bin
```

**`DiagnosticoCAM_completo.bin` começa em `0x0`. `DiagnosticoCAM.bin` é apenas a aplicação, em `0x10000`.** Não troque os endereços nem grave o arquivo da aplicação como se fosse a imagem completa. O reset para entrar e sair do modo de gravação é manual neste conjunto de fios.

## 4. Configurar o Wi-Fi de cada câmera

1. Após uma gravação completa e com IO0 livre, aguarde aparecer a rede **`ESPCAM-SETUP-...`**. Cada placa tem um sufixo diferente.
2. Pelo celular ou pelo adaptador Wi-Fi do PC, conecte nessa rede com a senha **`esp32cam123`**. Se o celular avisar que está sem internet, mantenha a conexão. Dados móveis ou VPN podem interferir no acesso local.
3. Abra explicitamente **`http://192.168.4.1/`** no navegador.
4. Digite o nome e a senha do **Wi-Fi de 2,4 GHz** do seu roteador e salve. Verifique maiúsculas, espaços e a senha.
5. A câmera reinicia. Volte o celular/PC para a rede normal. A rede ESPCAM-SETUP desaparece quando ela consegue entrar no roteador.
6. Descubra o IP pelo monitor, pela lista de clientes DHCP do roteador ou pelo monitor serial. No programa, preencha a faixa da rede e clique em **Buscar na rede**. Nesta instalação a faixa era `192.168.100.0/24`; outra rede pode usar `192.168.0.0/24` ou `192.168.1.0/24`.

Se a câmera não conseguir entrar na rede salva durante a inicialização, ela volta ao modo de configuração após aproximadamente **20 segundos**. Para trocar de roteador sem regravar, inicialize fora do alcance da rede antiga (ou desligue temporariamente o Wi-Fi antigo), conecte à rede ESPCAM-SETUP e salve os novos dados.

O PC pode ficar **por cabo Ethernet** no mesmo roteador; não precisa mudar para Wi-Fi para ver as imagens. O Wi-Fi do PC ou celular só é necessário para acessar a rede de configuração da placa. Todas as câmeras devem entrar na rede local acessível pelo PC; redes de convidados com isolamento de clientes podem bloquear o acesso. Bluetooth não participa.

Para acompanhar o IP pelo TTL em modo normal, sem IO0–GND:

```powershell
.\.venv\Scripts\python.exe -X utf8 firmware\monitor_serial.py --port COM5 --seconds 120
```

Depois de abrir o monitor, pressione RESET uma vez. A velocidade é 115200. Ou use `firmware\monitor_serial.bat`. Feche o monitor antes da próxima gravação.

## 5. Adicionar e testar no monitor

1. Execute **`iniciar.bat`**.
2. Clique em **+ Adicionar câmera**, informe o IP (exemplo `192.168.100.200`) e clique em **Conectar** no próprio painel. Também aceita `http://IP/capture` e endpoints JPEG/MJPEG personalizados.
3. A conexão individual preserva as leituras dos outros painéis. **Conectar / atualizar** reinicia a leitura de todos os endereços preenchidos.
4. Use a barra de rolagem ou a roda do mouse sobre a área das câmeras para acessar os painéis seguintes. **Remover** tira somente o painel, sem apagar o firmware nem desligar a placa.
5. Os endereços e o clareamento ficam em `config.json`, inclusive depois de fechar o programa. A busca preenche espaços vazios e cria painéis para os resultados excedentes. Pare as leituras antes de buscar. Adicionar/remover fica indisponível durante busca ou teste cronometrado.
6. Para testar, clique em **Teste de 30 segundos**. O monitor salva JSON em `relatorios`. **Salvar foto** salva em `capturas`; com Clarear imagem ligado, a foto recebe a correção do PC.

Não há mais limite de quatro painéis no software. A capacidade prática depende do Wi-Fi, do PC e da alimentação. O aplicativo solicita até duas imagens por segundo de cada câmera; isto é um monitor de bancada, sem gravação contínua de vídeo. Evite abrir vários leitores da mesma câmera durante testes de estabilidade.

Teste manual sem interface, usando os endereços de `config.json`:

```powershell
.\.venv\Scripts\python.exe -X utf8 testar_cameras.py --seconds 30
```

Ou informe os endereços explicitamente, repetindo `--url` para quantas câmeras quiser:

```powershell
.\.venv\Scripts\python.exe -X utf8 testar_cameras.py --seconds 30 --url 192.168.100.196 --url 192.168.100.197
```

Ele salva primeira/última foto original e `resultado.json` em uma subpasta de `relatorios`. Código **0** indica que todas enviaram imagens válidas sem falhas no intervalo; **2** indica falha ou configuração inválida. Antes desse teste, clique em **Parar** no monitor e feche outras páginas lendo imagens.

Para conferir uma imagem ou obter informações da placa no navegador: `http://IP/capture`, `http://IP/status` e `http://IP/`.

## 6. Problemas comuns

| Sintoma | O que verificar |
| --- | --- |
| Nenhuma COM aparece | Cabo USB com dados, porta USB e driver correspondente ao chip do TTL. Compare a lista com/sem o adaptador conectado. |
| Acesso negado / COM ocupada | Feche monitor serial, Arduino e qualquer outro processo usando a mesma porta. |
| `No serial data received` / falha ao conectar | IO0–GND **na câmera**, RESET depois de colocar o jumper, fonte funcional, TX/RX cruzados e GND comum. Reinicie em modo de gravação antes de repetir. |
| Log mostra `boot:0x13` na tentativa de gravar | A placa entrou em execução normal. Reveja IO0–GND e pressione RESET com o jumper instalado. Download normalmente mostra `boot:0x3`, `DOWNLOAD_BOOT` / `waiting for download`. |
| Após gravar fica `waiting for download` | Desligue, retire IO0–GND e religue. |
| Reinícios, brownout, watchdog ou flash acende sem imagem | Confira a fonte, tensão na placa, fios e boot log. O flash acender sozinho não comprova gravação nem funcionamento da câmera. |
| AP não aparece | Talvez ela já esteja no roteador. Veja DHCP/serial/busca. Se o Wi-Fi salvo estiver indisponível, reinicie e aguarde mais de 20 s. |
| HTTP 503 / câmera não inicializou | Veja `/status` e serial. Desligue antes de conferir o cabo flexível do sensor; confira também a alimentação. |
| Busca não encontra, mas o IP abre no navegador | Confira a faixa local e a porta/caminho; preencha o IP manualmente. A busca automática procura captura na porta 80 ou stream na 81. |
| PC por cabo não acessa câmera no Wi-Fi | Confirme o mesmo roteador/rede local, ausência de isolamento de convidados, VPN e regras de firewall. Não é necessário conectar o PC ao Wi-Fi para isso. |
| IP mudou | Use a busca ou a lista DHCP e atualize o painel. Uma reserva DHCP por MAC no roteador evita mudanças. |
| Imagem escura ou resolução baixa | Clarear imagem corrige sombras no PC, sem regravar. O perfil atual é 320×240 para estabilidade; não cria detalhes que o sensor não capturou. |

Uma fonte defeituosa foi identificada nesta bancada. Faça o teste com cada fonte/cabo antes de reunir várias câmeras. Dimensione a alimentação para a soma dos consumos e picos, com margem; a capacidade indicada na etiqueta não garante a tensão entregue na ponta de fios longos. Se usar duas fontes, cada uma deve alimentar seu próprio grupo, com divisores separados. Não é necessário interligar os GND dos dois grupos só para comunicação por Wi-Fi.

## 7. Firmware e recompilação opcional

O binário incluído é `3-qvga-dram`: JPEG **320×240**, qualidade 18, XCLK de 10 MHz, um buffer em DRAM e flash LED desligado. Esse perfil corrigiu os JPEGs incompletos observados com a configuração anterior. O clareamento é posterior à captura, no PC. Câmera 1 ainda usa `2-qvga-dram`, com o mesmo perfil de imagem; não é necessário atualizá-la para usar o monitor novo.

O código está em `firmware\DiagnosticoCAM\DiagnosticoCAM.ino`. Para estudar ou modificar, instale Arduino IDE e o pacote **esp32 by Espressif Systems 3.3.8**, selecione **AI Thinker ESP32-CAM**, flash 4 MB, modo DIO, frequência de flash 40 MHz e partição **Huge APP (3MB No OTA/1MB SPIFFS)**, quando estas opções estiverem disponíveis. Abra o `.ino`, compile e grave pela IDE com o mesmo procedimento físico de IO0/RESET. A IDE usa seus próprios binários; não atualiza automaticamente os arquivos `firmware\bin` nem o manifesto do nosso gravador.

`firmware\compilar_local.py` recompila e atualiza o pacote binário/manifesto, mas foi preparado para os caminhos e versões do Arduino15 desta máquina: core/SDK **3.3.8** e ferramenta **esp-x32/2601** no perfil do usuário. Em outro PC confira esses caminhos e instale os componentes correspondentes antes de usá-lo. Para apenas reproduzir a gravação, use os binários fornecidos e pule a recompilação.

Referências oficiais: [instalação do esptool e ambiente virtual](https://docs.espressif.com/projects/esptool/en/latest/esp32/installation.html), [seleção do modo de boot e logs](https://docs.espressif.com/projects/esptool/en/latest/esp32/advanced-topics/boot-mode-selection.html), [conexão serial e alimentação](https://docs.espressif.com/projects/esptool/en/latest/esp32/esptool/serial-connection.html), [instalação do Arduino-ESP32](https://docs.espressif.com/projects/arduino-esp32/en/latest/installing.html).
