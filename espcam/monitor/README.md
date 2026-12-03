# Monitor ESP32-CAM

Aplicativo nativo para Windows/Python que lê câmeras por rede local, valida imagens JPEG e ajuda a testar a bancada. Agora permite **adicionar e remover câmeras**, sem o limite anterior de quatro painéis. Os endereços atuais e o clareamento foram preservados.

## Começar

1. No computador já preparado, execute **`iniciar.bat`**. Em outro computador, extraia o pacote, instale Python 3.10+ com Tcl/Tk e execute **`instalar.bat`** primeiro.
2. Ligue as câmeras a fontes de 5 V funcionais. As placas precisam ter firmware e Wi-Fi configurados. As quatro atuais já foram programadas; trocar de PC não exige gravá-las novamente.
3. Clique em **Conectar / atualizar** para ler os endereços salvos, ou em **+ Adicionar câmera**, preencha o IP e use **Conectar** no painel novo.

O PC pode continuar por cabo Ethernet no mesmo roteador das câmeras. Elas usam Wi-Fi de 2,4 GHz. Bluetooth não é utilizado.

**Procedimento completo de gravação, ligações do TTL, configuração Wi-Fi, comandos manuais e solução de problemas: [GUIA_GRAVACAO.md](GUIA_GRAVACAO.md).**

## Controles

| Controle | Comportamento |
| --- | --- |
| + Adicionar câmera | Cria um painel editável. Não interrompe as câmeras em leitura. |
| Conectar no painel | Inicia ou reinicia somente aquela câmera. |
| Remover no painel | Retira o painel e encerra seu leitor. Não altera a placa. Os painéis seguintes são renumerados. |
| Conectar / atualizar | Reinicia a leitura de todos os endereços preenchidos. |
| Barra de rolagem / roda do mouse | Mostra os painéis seguintes quando não cabem na janela. |
| Buscar na rede | Com a leitura parada, procura JPEG na faixa indicada, preenche painéis vazios e adiciona os que faltarem. |
| Clarear imagem | Aplica correção suave de sombras no PC, sem modificar o firmware. A preferência é salva. |
| Salvar foto | Salva a imagem atual em `capturas`; aplica clareamento se a opção estiver marcada. |
| Teste de 30 segundos | Observa todas as câmeras configuradas e salva relatório em `relatorios`. Adicionar/remover fica bloqueado durante o teste. |
| Parar | Encerra leituras ou cancela busca/teste. Preserva estatísticas para exportação. |
| Exportar relatório | Salva JSON com os resultados e endereços de todos os painéis. |

O contador acompanha o total de painéis. Painéis vazios não são câmeras testadas. Endereços repetidos são rejeitados; a busca reconhece como iguais `http://IP/capture` e `http://IP:80/capture`. Usar um hostname e um IP para a mesma placa pode ainda criar dois leitores: mantenha um endereço por dispositivo.

A lista inteira fica em `config.json` e é restaurada ao abrir o aplicativo. Pode haver zero, quatro ou mais câmeras. As configurações antigas de quatro entradas continuam compatíveis. Sem configuração anterior, o programa começa com um painel vazio; `config.example.json` mostra o formato.

Não há teto fixo de câmeras no aplicativo; Wi-Fi, PC e fontes limitam a capacidade prática. A leitura é de até **2 imagens/s por câmera**, não uma gravação contínua de vídeo. Cada imagem é decodificada para confirmar que o JPEG está completo. Imagem antiga recebe aviso se a conexão falhar. Falta de resposta sozinha não confirma defeito de hardware.

## Usar em outra máquina

Copie e extraia **a pasta completa** do ZIP. Execute `instalar.bat` para criar o ambiente Python local e instalar as dependências. Os arquivos `.bat` usam `.venv` quando ela existe; caso contrário, usam o `python` do sistema. O ZIP inclui os endereços desta instalação em `config.json`; se mudar de roteador/sub-rede, faça nova busca ou altere os IPs.

O pacote contém código, firmware pronto, manifesto de integridade, guia e testes. Não contém senhas Wi-Fi do roteador, ambientes Python, fotos, relatórios antigos, logs ou backups de firmware. As credenciais ficam na memória de cada câmera. A instalação das dependências precisa de internet; depois a visualização funciona na rede local.

Para instalar apenas o monitor, sem ferramentas de gravação:

```powershell
python -m pip install -r requirements.txt
python -X utf8 monitor.py
```

## Comandos de diagnóstico

Com o Python do ambiente criado pelo instalador, na raiz do projeto:

```powershell
# Abrir e conectar aos endereços salvos
.\.venv\Scripts\python.exe -X utf8 monitor.py --connect

# Buscar sem abrir a interface: ajuste a faixa à rede atual
.\.venv\Scripts\python.exe -X utf8 monitor.py --scan --subnet 192.168.100.0/24

# Validar uma imagem
.\.venv\Scripts\python.exe -X utf8 monitor.py --probe 192.168.100.196

# Testar todos os IPs salvos por 30 segundos, com fotos originais e JSON
.\.venv\Scripts\python.exe -X utf8 testar_cameras.py --seconds 30
```

Use `testar_cameras.bat` para o último comando com dois cliques. Pare a interface e feche outros leitores antes de avaliar estabilidade. Os relatórios ficam em `relatorios/teste_http_.../resultado.json`. O teste sem interface aceita `--url` repetido, também sem limite de quatro, e retorna 0 somente quando todas enviam imagens válidas sem falhas no intervalo; caso contrário, retorna 2.

## Inventário da bancada

| Câmera | IP salvo em 16/11/2026 | MAC | Firmware |
| --- | --- | --- | --- |
| 1 | 192.168.100.196 | 08:b6:1f:29:07:7c | 2-qvga-dram |
| 2 | 192.168.100.197 | 08:b6:1f:29:0a:24 | 3-qvga-dram |
| 3 | 192.168.100.198 | 08:b6:1f:29:03:f8 | 3-qvga-dram |
| 4 | 192.168.100.199 | 08:b6:1f:28:fd:e0 | 3-qvga-dram |

IPs DHCP podem mudar; considere reservas por MAC no roteador. Todas foram gravadas e produziram JPEG completo em testes individuais. As câmeras 1 e 2 também passaram juntas por um teste de 30 segundos sem falhas. A validação final das quatro simultâneas deve ser repetida com alimentação confiável: uma das fontes foi identificada como defeituosa. Os testes automatizados de software com mais painéis usam imagens simuladas e não comprovam capacidade de várias câmeras físicas juntas.

O firmware pronto usa QVGA 320×240, um buffer em DRAM e XCLK 10 MHz. Esse perfil resolveu a imagem incompleta observada na configuração anterior. Não é preciso regravar para usar a interface nova ou o clareamento.

## Verificação do software

```powershell
.\.venv\Scripts\python.exe -m unittest discover -s tests -v
```

Os testes incluem validação JPEG/MJPEG, recuperação dos leitores, descarte de eventos depois de parar/remover, persistência de mais de quatro câmeras, descoberta sem duplicar porta padrão, rolagem, teste paralelo de seis câmeras simuladas e proteção de integridade no gravador. Os testes da interface usam Tk real quando disponível e configurações temporárias; não alteram suas placas.
