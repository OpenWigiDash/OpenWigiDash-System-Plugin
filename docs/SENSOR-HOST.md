# OpenWigiDash Sensor Host (temperatura do CPU)

Decisão do Victor (3/12/2026): a temperatura do CPU entra no System Info, desde que nada fique rodando o tempo
todo nem pese no boot do Windows. Revê a decisão de 2/11/2026 em [SYSTEM-INFO.md](SYSTEM-INFO.md).

## Por que um helper

O Windows não entrega a temperatura do processador a um programa comum (testes em SYSTEM-INFO.md). Ela fica nos
registradores do processador, que só um driver de kernel lê. O caminho escolhido:

- **LibreHardwareMonitorLib** (NuGet, 0.9.6), só com a parte de CPU ligada.
- **Driver PawnIO** (namazso), que o LibreHardwareMonitor usa desde a 0.9.5. O WinRing0, o driver antigo, é
  bloqueado pelo Defender. **Não usamos WinRing0.**
- O PawnIO só abre para processo **elevado**. O Manager roda sem admin, então a leitura fica num exe à parte, o
  **OpenWigiDash Sensor Host**, chamado sob demanda por uma tarefa agendada.

## Nomes

| O quê | Nome |
| --- | --- |
| Executável | `OpenWigiDash.SensorHost.exe` (projeto `SensorHost/`, produto "OpenWigiDash Sensor Host") |
| Pasta instalada | `C:\Program Files\OpenWigiDash\SensorHost\`, ao lado de `Service`, `Manager` e `Widgets` do instalador |
| Tarefa agendada | `\OpenWigiDash\Sensor Host (<usuário>)`, na pasta própria "OpenWigiDash" do Agendador de Tarefas |
| Named pipe | `\\.\pipe\OpenWigiDash.SensorHost.<SID do usuário>`, no padrão do `OpenWigiDash.v1` do serviço |
| Log | `%ProgramData%\OpenWigiDash\logs\sensor-host.log` |
| Classes no plugin | `SensorHostClient` (conexão e leituras), `SensorHostSetup` (instalar, remover, disparar a tarefa) |
| Classes no helper | `SensorPipeServer`, `CpuThermometer`, `SensorHostInstaller`, `SensorHostTask` |
| Compartilhado | `SensorHost/Shared/`: `SensorHostNames`, `SensorHostProtocol`, `PawnIoDriver`, `ProcessIdentity`, `CpuSensorPicker` |
| Métrica | `MetricKind.CpuTemperature`, "CPU — temperatura", título "CPU °C" |

## Instalação (um UAC, na primeira vez)

Na tela de opções ("Instalar o sensor de temperatura") ou com um toque no tile, que mostra "Toque para instalar".
O plugin roda a cópia do helper que vem no pacote (`SensorHost\` dentro da pasta do plugin) com o verbo "runas":
`OpenWigiDash.SensorHost.exe install --user <SID>`. Elevado, ele:

1. Copia o helper para `C:\Program Files\OpenWigiDash\SensorHost\`. Tem que ser uma pasta onde só administrador
   escreve: a tarefa roda esse exe elevado, e um exe numa pasta do usuário viraria um jeito de qualquer programa
   ganhar admin sem UAC.
2. Se o PawnIO não estiver instalado (ou for anterior à 2.0), baixa o instalador oficial 2.2.0 da release do GitHub
   (`namazso/PawnIO.Setup`) para essa pasta, confere o SHA256 fixado e roda **`-install -silent`**. O modo
   silencioso e o código 3010 ("reiniciar") vêm do manifesto do winget (`namazso.PawnIO` 2.2.0, `InstallerSwitches`
   e `InstallerSuccessCodes`). O instalador não vai no pacote porque a licença dele não permite redistribuir.
3. Registra a tarefa (COM do Agendador; `schtasks /create /xml` se o COM falhar):
   - **sem gatilho**: não roda no boot nem em horário nenhum;
   - roda como **SYSTEM**, com `serve --user <SID>`: o helper atende só esse usuário. Até a versão 2 do protocolo
     (8/12/2026) rodava como o próprio usuário com "privilégios mais altos", mas numa conta sem admin isso é o token
     comum, e o PawnIO não abre (o tile ficava em "Precisa de admin");
   - ACL da tarefa: administradores e sistema com controle total, o usuário com leitura e execução (é o que deixa o
     `schtasks /run` sem UAC);
   - uma instância por vez, sem limite de tempo (o helper sai sozinho), roda na bateria.

"Remover o sensor" faz o inverso (`uninstall`): tira a tarefa e a pasta. O PawnIO fica, porque é compartilhado com
outros programas (LibreHardwareMonitor, FanControl, etc.), como fazem os outros apps que instalam ele.

## Leitura

1. O coletor do System Info pede a temperatura a cada intervalo (`SensorHostClient.Read`).
2. Sem conexão, o plugin dispara a tarefa (`schtasks /run /tn "\OpenWigiDash\Sensor Host (<usuário>)"`). O Windows
   sobe o helper elevado sem UAC.
3. O helper cria o pipe e o plugin conecta. A conversa é uma linha de texto por mensagem:

   ```
   plugin → HELLO 1      helper → HELLO 1 ready   (ou no-driver, not-elevated, no-sensor)
   plugin → READ         helper → TEMP 63.5       (ou NONE)
   plugin → BYE
   ```

4. O plugin pede uma leitura por segundo, mesmo com o gráfico mais lento: é o sinal de vida.

## Quando o helper sai

Ninguém mata o processo: o plugin roda sem admin e não consegue. O helper sai sozinho quando:

- **o pipe fecha**: o plugin fecha quando os pedidos param por 15 s (widget fora da tela, página trocada, tela em
  repouso) ou quando o Manager fecha. Se o Manager morrer, o Windows fecha o pipe junto;
- **fica 10 s sem pedido** com o pipe aberto (plugin travado);
- **ninguém conecta** em 20 s depois de iniciado;
- recebe `BYE`.

Quando o widget volta para a tela, o plugin dispara a tarefa de novo.

## Quem pode falar com quem

- **Pipe:** ACL só com o próprio usuário (leitura e escrita) e o sistema, e negado para a rede. Criado com
  `FirstPipeInstance`: se outro processo já tiver um pipe com o nome, o helper não sobe.
- **Helper confere o cliente:** o processo do outro lado tem que ser o `OpenWigiDashManager.exe` da mesma sessão
  do Windows. Outro processo é recusado e o helper sai.
- **Plugin confere o servidor:** o processo dono do pipe tem que ser o `OpenWigiDash.SensorHost.exe` de Program
  Files. Um pipe com o mesmo nome criado por outro programa é recusado.
- Nada é extraído para o `%TEMP%` do usuário: o helper é self-contained e arquivo único, com as DLLs dentro do exe.

## Estados no tile e na tela de opções

| Estado | Tile | Tela de opções |
| --- | --- | --- |
| Sem sensor instalado | "Toque para instalar" | Botão "Instalar o sensor de temperatura" |
| Ligando | "Ligando o sensor" | Informação |
| Lendo | a temperatura | "Sensor ligado e lendo a temperatura." |
| Helper de outra versão do protocolo | "Toque para atualizar" | "Reinstalar o sensor" |
| PawnIO ausente | "Toque para instalar" | Erro, com o botão |
| Helper sem admin (não acontece com a tarefa como SYSTEM) | "Precisa de admin" | Erro |
| Processador sem sensor conhecido | "Sem sensor" | Erro, com o log |

## Pacote

O publish do plugin (deploy.ps1, `dotnet pack`, release) roda o target `PublishSensorHost`, que publica o helper
self-contained (win-x64, arquivo único comprimido) em `SensorHost\`. O Manager é self-contained, então o PC pode
não ter o runtime do .NET; por isso o helper leva o próprio. O pacote do plugin cresce com isso. Para pular, use
`-p:SkipSensorHost=true`.

## Teste no PC

1. `.\deploy.ps1 -RestartManager`.
2. System Info → Monitor "CPU — temperatura". O tile mostra "Toque para instalar".
3. "Instalar o sensor de temperatura": um UAC. Conferir `C:\Program Files\OpenWigiDash\SensorHost\` e a tarefa em
   Agendador de Tarefas > OpenWigiDash > "Sensor Host (<usuário>)", sem gatilho.
4. O tile mostra a temperatura (comparar com o LibreHardwareMonitor ou o HWiNFO; no Ryzen é o Tctl/Tdie).
5. Trocar de página: em até ~15 s o `OpenWigiDash.SensorHost.exe` some do Gerenciador de Tarefas. Voltar: ele sobe
   de novo, sem UAC.
6. Fechar o Manager com o widget na tela: o helper sai na hora.
7. Reiniciar o Windows: nada do OpenWigiDash Sensor Host no boot (Gerenciador de Tarefas > Inicializar).
8. "Remover o sensor": a tarefa e a pasta somem; o PawnIO continua em "Aplicativos instalados".
