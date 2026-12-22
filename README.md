# System para o WigiDash (OpenWigiDashManager)

Plugin de widgets do sistema para o painel WigiDash da G.SKILL, no
[OpenWigiDashManager](https://github.com/OpenWigiDash/OpenWigiDashManager) (.NET 10, SDK 3.0). Substitui o
plugin "System" do Stream Deck.

## Widgets

| Widget | O que faz |
| --- | --- |
| Open Application | Abre um app com o ícone dele. Toque abre (ou traz para a frente, se já está aberto); long-press fecha ou força o fechamento; uma bolinha verde no canto mostra que o app está aberto |
| Audio Device | Troca a placa de som padrão do Windows (saída, entrada ou as duas juntas). Cada toque passa para o próximo de uma lista (carrossel), long-press volta para o primeiro |
| Execute | Roda um programa (.exe, .bat, .cmd, .ps1, atalho) com argumentos e pasta de execução, ou um comando inline no cmd/PowerShell. O tile fica verde quando dá certo e vermelho quando falha |
| System Info | Uma métrica do PC (CPU, GPU, RAM, VRAM, rede, disco, ping) com o valor grande e um minigráfico em tempo real, como o System Vitals do Stream Deck. Sem programa de terceiros, a não ser a temperatura do CPU, que instala o OpenWigiDash Sensor Host na primeira vez ([docs/SENSOR-HOST.md](docs/SENSOR-HOST.md)) |
| Bluetooth Radio | Liga e desliga o Bluetooth do PC, como a chave da Central de Ações. Bolinha verde = ligado |
| Bluetooth Device | Conecta e desconecta um aparelho pareado (fone, caixa, controle...). Bolinha verde = conectado; com o Bluetooth desligado, liga antes ([Bluetooth](#bluetooth)) |
| Multimedia | Botão de mídia do Windows, como o Multimedia do Stream Deck: tocar/pausar, próxima, anterior, parar, volume +, volume − e mudo. Vale para qualquer player ([Mídia](#mídia)) |
| Now Playing | O que está tocando no Windows: capa, título, artista, app e progresso. Toque pausa, deslizar troca de faixa; no Large, botões anterior/tocar/próxima ([Mídia](#mídia)) |

Tamanhos: Mini (meia célula) e Small (o 1x1 da grade antiga). O System Info também tem Wide e Large; o Now Playing tem
Small, Wide e Large.

Próximos: os outros do System do Stream Deck (Website, Hotkey, Text). Ver [docs/PLANO.md](docs/PLANO.md).

## Open Application

A lista de apps é a mesma de "Todos os apps" do menu Iniciar (`shell:AppsFolder`): programas comuns e apps da
Microsoft Store juntos, com o ícone que o Windows mostra.

O widget guarda o **id do app no Iniciar**, não o caminho do exe. Apps Electron (Discord, Slack, etc.) instalam
cada versão numa pasta `app-x.y.z` e apagam a anterior; quem guarda esse caminho fica com o ícone quebrado depois
da atualização (o problema do plugin do Stream Deck). Aqui o Windows resolve o alvo atual toda vez: ao carregar,
ao acordar a tela, a cada minuto e sempre que o app abre.

Opções:

- **Título**: texto embaixo do ícone (vazio = só o ícone).
- **App**: busca pelo nome, com ícone.
- **Argumentos**: passados ao app ao abrir, como na linha de comando (aceita `%USERPROFILE%`). Exemplo: o app
  "Conexão de Área de Trabalho Remota" com `/v:MEU-PC /f` conecta direto no MEU-PC em tela cheia; um arquivo `.rdp`
  também serve (`"%USERPROFILE%\Documents\MEU-PC.rdp"`). O Iniciar não repassa argumentos, então com argumentos o
  app comum abre direto pelo exe do atalho (com os argumentos do próprio atalho antes; no Squirrel, em
  `--process-start-args`) e o da Store é ativado pelo AUMID. Para vários tiles do mesmo app com argumentos diferentes,
  desligue "Trazer para a frente", senão o toque só mostra a janela que já está aberta.
- **Ícone do PC**: troca o ícone do app por uma imagem (.png, .jpg, .bmp, .gif) ou pelo ícone de um .ico, .exe ou
  .dll. O arquivo é copiado para o widget, então pode ser apagado depois. "Usar o ícone do app" volta ao padrão.
  Serve para apps que só trazem ícone pequeno: o PresentMon da Intel, por exemplo, vai só até 48 px e fica borrado
  quando ampliado no tile.
- **Long press**: não fazer nada, fechar o app (como clicar no X) ou forçar o fechamento.
- **Trazer para a frente se já estiver aberto**: desligado, o toque sempre abre de novo.

## Audio Device

- **Trocar**: só a saída, só a entrada, ou entrada e saída. **Papel**: padrão, comunicações ou os dois.
- **Entrada e saída**: a lista é de saídas e cada uma leva junto uma entrada, trocadas no mesmo toque (ex.: fone do
  headset + microfone do headset; caixas de som + microfone da webcam). Ao adicionar a saída, a entrada do mesmo
  aparelho já vem marcada quando dá para saber pelo adaptador; dá para trocar ou deixar "Não mudar a entrada". Quem
  manda na posição do carrossel é a saída. Mudar de "Só a saída" para "Entrada e saída" mantém a lista e sugere os
  pares.
- **Dispositivos**: lista de 2 ou mais; cada toque vai para o próximo ligado, dando a volta. Bolinhas no topo do tile
  mostram qual está em uso.
- **Reconhecer o dispositivo**: Fuzzy (padrão) acha o headset sem fio mesmo quando o dongle USB muda de porta e o
  Windows cria outro id com nome "2- ..."; Exato usa só o id.
- **Ícone** por dispositivo: automático pelo nome, um da lista (alto-falante, fone, headset, microfone, webcam,
  monitor...) ou uma imagem sua.
- O tile acompanha quando o padrão é trocado por fora (Painel de Som, outro app).

## Execute

Botão que roda alguma coisa no PC. Não tem o contexto de um app como o Open Application, então o ícone, o título e o
fundo são escolhidos à mão.

- **Executar**: programa ou arquivo, ou comando.
  - **Programa**: caminho (com "Procurar…" ou colado; aceita `%USERPROFILE%` e aspas), **Argumentos** e **Pasta de
    execução** (vazia = a pasta do arquivo). `.exe`, `.bat` e `.cmd` rodam direto; `.ps1` roda no PowerShell; atalhos,
    pastas, links e documentos abrem pelo Windows, como um duplo clique.
  - **Comando**: no cmd (várias linhas rodam em sequência), no Windows PowerShell ou no PowerShell 7 (script inteiro,
    com várias linhas). Pasta de execução vazia = a pasta do usuário.
- **Acionar com**: toque (padrão) ou long-press. No long-press o toque não faz nada, o que evita disparar sem querer
  ações como bloquear o PC.
- **Janela**: normal, minimizada, maximizada ou oculta. Com janela, comando e `.ps1` podem **manter a janela aberta**.
- **Esperar terminar e conferir o resultado**: verde se sair com código 0, vermelho se não; enquanto roda, um relógio
  azul no canto, e o long-press encerra. Desligado, verde = abriu. Ao mudar para Comando, já vem ligado e sem janela.
- **Executar como administrador**: o Windows mostra o UAC no PC; "Não" no UAC fica vermelho.
- **Aparência**: título, ícone da lista (inclui uma categoria "Ações": terminal, código, raio, pasta...), imagem do PC
  (como no Open Application), tamanho da imagem e cor de fundo. Automático = o ícone do programa, ou terminal para
  scripts e comandos.
- **Testar**: roda dali mesmo e mostra o resultado, o código de saída e, sem janela, o fim do que o programa escreveu.

Um toque enquanto ainda está rodando é ignorado, para não abrir duas vezes.

## System Info

Um widget só, que vira CPU, GPU, rede, disco ou SSD conforme a opção **Monitor**. Tudo vem do próprio Windows (contadores
de desempenho, DXGI e o kernel gráfico), sem admin e sem HWiNFO, LibreHardwareMonitor ou parecidos.

| Métrica | De onde vem |
| --- | --- |
| CPU %, RAM %, Disco % de atividade, Rede ↓/↑ | Contadores do Windows (os mesmos do Gerenciador de Tarefas) |
| GPU %, VRAM % | Contadores `GPU Engine` e `GPU Adapter Memory` |
| GPU °C, GPU % do limite de energia | Kernel gráfico (`D3DKMT`), driver WDDM 2.9+ |
| SSD °C | Consulta de temperatura do disco (`IOCTL_STORAGE_QUERY_PROPERTY`), SSD NVMe. Escolha o disco e o sensor (composta ou o mais quente) |
| CPU W | `Energy Meter` (RAPL), só em PCs que publicam isso para o Windows |
| GPU W | `nvml.dll` que vem com o driver NVIDIA (sem ela, a opção some) |
| Ping | Google, Cloudflare ou um host seu |
| CPU °C | OpenWigiDash Sensor Host (LibreHardwareMonitor + driver PawnIO), instalado com um UAC na primeira vez |
| FPS | Quadros do app em primeiro plano, pelos eventos de present do DirectX no ETW (como o PresentMon e a Game Bar), lidos pelo OpenWigiDash Sensor Host. Nada é injetado no jogo. Sem o PawnIO. Opção para mostrar o nome do jogo no rodapé |

CPU °C e FPS precisam de admin para ler; quem lê é o Sensor Host, uma tarefa agendada sem gatilho que só roda com o
widget na tela. Ver [docs/SENSOR-HOST.md](docs/SENSOR-HOST.md).

Aparência como no System Vitals: seis estilos de gráfico, temas prontos (azul-marinho, verde-limão, azul), a paleta de
32 cores dele, tamanho, cor e contorno do título e do valor, unidade em sobrescrito, "Base ↑" e alerta por cor acima
de um valor. Toque abre o Gerenciador de Tarefas (ou outro programa). Fonte Rajdhani (licença OFL, em `Fonts/`).

## Mídia

Os widgets Multimedia e Now Playing usam o controle de mídia do Windows (`GlobalSystemMediaTransportControlsSessionManager`),
o mesmo do painel que aparece com as teclas de mídia. Funcionam com qualquer app que aparece ali: Spotify, Apple Music,
Media Player, VLC, YouTube e outros sites no Chrome, Edge ou Firefox. Sem programa extra e sem login.

- **App**: "O que o Windows estiver tocando" (padrão) segue a sessão que o Windows considera atual, a mesma que as teclas de
  mídia controlam. Ou fixe um app da lista (os que têm mídia aberta agora): o widget ignora os outros e fica apagado com o
  app fechado. Navegador com várias abas tocando conta como um app só, e vale a aba que está tocando.
- **Sem nenhum player aberto**, o Multimedia sem app fixo manda a tecla de mídia mesmo assim, como um teclado multimídia.
  Players que não usam o controle do Windows ainda recebem.

### Multimedia

- **Ação**: tocar/pausar, próxima faixa, faixa anterior, parar, aumentar o volume, diminuir o volume ou mudo.
- Tocar/pausar mostra pausa enquanto toca (com a bolinha verde) e o nome da música no Small. "Parar" pausa nos players que
  não têm parar.
- Volume: o da saída padrão do Windows, o mesmo da barra de tarefas. O tile mostra o nível ("45%"); **Passo** de 1, 2, 5
  (padrão) ou 10 pontos, sempre em múltiplos (de 47% sobe para 50%). Segurando Volume + ou −, continua mudando. Subir o
  volume tira do mudo. O mudo mostra o alto-falante cortado. Acompanha mudanças feitas por fora (teclado, barra de
  tarefas) e a troca da saída padrão (Audio Device).
- Player recusou (ex.: "próxima" num vídeo ao vivo): borda vermelha por 2 s.

### Now Playing

- **Small**: capa no tile todo, título e artista por cima e uma barra fina de progresso embaixo.
- **Wide**: capa à esquerda; nome do app, título, artista e a barra com tempo decorrido e total à direita.
- **Large**: capa e textos em cima (título em até duas linhas) e uma faixa de botões embaixo: anterior, tocar/pausar e
  próxima (apagados quando o player não oferece).
- Pausado, a capa fica apagada com um "play" no meio. Sem capa, mostra o ícone do app. Miniatura de vídeo (16:9) é
  cortada para caber.
- Toque pausa ou volta a tocar; deslizar para a esquerda vai para a próxima e para a direita, para a anterior.
- A barra anda sozinha a cada segundo enquanto toca, e para com a tela em repouso.

## Requisitos

- Windows 10 ou 11.
- [OpenWigiDashManager](https://github.com/OpenWigiDash/OpenWigiDashManager) instalado pelo
  `OpenWigiDash-Setup.exe` da [release](https://github.com/OpenWigiDash/OpenWigiDashManager/releases) dele.

## Desenvolvimento

```powershell
dotnet test tests/SystemPlugin.Tests
.\deploy.ps1 -RestartManager   # publica em %LOCALAPPDATA%\OpenWigiDash\Widgets\OpenWigiDash.SystemPlugin
```

Para compilar contra o SDK do repo do Manager clonado ao lado: `-p:UseLocalOpenWigiSdk=true`.

Publicação: workflow **Release Widget** (`release.yml`) na `main`, com a versão sem o "v".

## Bluetooth

Tudo sem admin e sem programa de terceiros.

- **Bluetooth Radio**: usa a API de rádios do Windows (`Windows.Devices.Radios`), a mesma da Central de Ações. Leva
  cerca de meio segundo.
- **Bluetooth Device**: a lista é a dos aparelhos clássicos pareados no Windows (para parear um novo, use as
  Configurações). Fones, headsets e caixas conectam e desconectam pelo mesmo pedido que o "Conectar" das
  Configurações faz ao driver de áudio. O fone às vezes ignora o primeiro pedido, então o widget tenta até 4 vezes
  (relógio azul no tile enquanto isso, uns 5 a 20 s). Os outros aparelhos (controle, teclado, celular) desconectam
  desligando os serviços deles no Windows; conectar religa. Funciona com a maioria, mas depende do aparelho.
- Aparelhos só Bluetooth LE (mouse, por exemplo) não aparecem: o Windows decide sozinho quando eles conectam.
