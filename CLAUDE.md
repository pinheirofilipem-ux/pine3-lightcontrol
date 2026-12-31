# Pine3 Light Control — instruções para o Claude Code

App de tray para Windows (WPF, .NET 10) que controla entidades do Home Assistant e as
combina em cenas. Irmã do pine3-monitor (mesmo estilo: tema Fluent, cartões, tray,
Inno Setup, CI em Windows). Os controladores Bluetooth SP110E (app LED Hue) entram pelo
HA, com a integração em `custom_components/sp110e`.

## Regras
- Responder em PT-PT. Comentários do código em PT; texto da UI em inglês (como o pine3-monitor).
- `Pine3LightControl.Core` (net10.0) **não** pode usar APIs do Windows: é o que os testes cobrem.
- Hardware real (gráfica/RAM) só se testa no PC do utilizador: nunca alargar endereços SMBus,
  PIDs aceites ou escritas persistentes sem confirmação dele.
- OpenRGB: `Core/OpenRgb` fala o protocolo SDK v1 (TCP 6742; formato confirmado no código do
  OpenRGB release_1.1). Dispositivos com o mesmo nome formam uma luz (`OpenRgbLight`); brilho =
  cor escalada (modo Direct). Placa de referência 6950 XT = Cooler Master `2516:014D`, RAM
  Vengeance RGB Pro DDR4 por SMBus (precisa do OpenRGB como administrador + PawnIO).
- RGB do PC sem software extra: `Core/PcRgb` (protocolos, testados com HID/SMBus falsos) e
  `src/Pine3LightControl/PcRgb` (HidSharp, PawnIO). Gráfica: Cooler Master CMR6000 (2516:014D,
  interface 1, relatórios de 65 bytes). Memória: Corsair DRAM 0x58–0x5F, só PIDs Vengeance RGB
  Pro DDR4 com CRC certo, modo direto (volátil); firmware < 4 grava efeito estático (debounce).
  Mutex global `Global\Access_SMBUS.HTP.Method` partilhado com o Pine3 Monitor/LHM.
  Rato: Logitech HID++ 2.0 pelo recetor 046D:C539 (coleção de 20 bytes), feature 0x8070
  (SET_EFFECT 0x30 sem persistência) ou 0x8071 (o G903 HERO: CONTROL 0x50 01 03 05 e SET 0x10
  com data[12]=1, como o OpenRGB; o CONTROL repete-se após 20 s parado ou falha, porque o rato
  adormece e o firmware retoma o RGB). Teclado: Ducky OK-M 75 (28E9:31C6) por VIA 12 (usage page
  0xFF60, relatórios de 64 bytes + report ID; só com fio: o recetor 2.4 GHz 056D:C077 não passa o VIA), canal 3 = teclas, 2 = lateral; nunca envia 0x09 (gravar na EEPROM).
- A app corre como administrador (requireAdministrator) e arranca por tarefa agendada; o
  instalador é para todo o sistema. PawnIOLib.dll + SmbusI801.bin vêm de `tools/get-pawnio.ps1`.
- Cenas: `Core/Scenes` (`SceneEngine.Capture/Apply`), guardadas em `AppConfig.Scenes`. O rato e o
  teclado (`LightHub.IsPeripheral`) não entram nas cenas nem no "All on/off": configuram-se na
  página PC RGB. O último estado de cada luz do PC fica em `PcRgb.LastState` e é reposto quando
  a luz é detetada; o teclado é detetado sozinho quando se liga o cabo (`DeviceList.Changed`).
- Gráfica e memórias **a pedido** por omissão (0.7.0, `PcRgb.KeepConnected = false`): o canal USB
  do LED e o SMBus (PawnIO) só abrem para enviar e fecham 5 s depois (`OnDemandHid/Smbus`); ao
  arrancar não se lhes envia nada (`IPresettable` só põe o último estado na UI) e a lista de
  memórias vem de `PcRgb.MemoryModules` (o SMBus só é varrido no "Save and detect"). O
  utilizador teve falhas do driver da gráfica em jogos e pediu que nada ficasse ligado.
- Gravação nos dispositivos: só a pedido (botão + confirmação). Memórias: efeito estático
  (config. de efeito + cores, `SaveToDeviceAsync`). Gráfica: a cor vai pelo HID e a
  gravação é a função oficial da AMD `ADL2_Adapter_Radeon_Usb_Led_Flash_Save` (atiadlxx.dll do
  driver, `PcRgb/AdlRadeonLed.cs`, radeonusbled.h do ADL SDK). Não inventar comandos HID de gravação.
- Toda a luz implementa `ILight` (via `LightBase`); os comandos passam por uma `SendQueue`
  (o último valor de cada tipo ganha) para os sliders não inundarem o HA.
- Versão Linux (0.8.0): `src/Pine3LightControl.Linux` (Avalonia 12, sem root). Partilha o Core e os
  ViewModels (`#if LINUX` no `LightVm`); a janela é uma cópia da do WPF: uma alteração à UI faz-se
  nas duas. HID por `/dev/hidrawN` (um hidraw é a interface inteira, com vários report IDs: o
  tamanho a escrever vem do descritor, `Core/PcRgb/Linux`), SMBus por i2c-dev só no i801 e nunca com
  `I2C_SLAVE_FORCE`. Acesso por udev (`packaging/linux`); o do SMBus é opcional
  (`enable-memory.sh`). Não há gravação na gráfica (a ADL é do driver Windows). Token em claro num
  ficheiro 0600. Em Linux só a gráfica foi confirmada em hardware real (Bazzite: usar o .tar.gz, não há apt).
  `EnableSessionManagement = false` no `Program.cs`: sem isso a app cancela o encerrar/reiniciar do KDE (0.9.1).
  Ler o sysfs com `SysfsDevices.ReadBytes`, nunca `File.ReadAllBytes` (o tamanho anunciado é falso; 0.8.1).
- Novos comandos/estado: acrescentar testes em `tests/` e correr `dotnet test`.
- Versão: subir em `src/Pine3LightControl/Pine3LightControl.csproj` e `installer.iss` (o CI confere; a versão Linux lê a do .csproj).
- Integração do Home Assistant em `custom_components/sp110e` (Python, HA ≥ 2025.2):
  protocolo em `protocol.py` (sem dependências), ligação em `device.py` (bleak-retry-connector,
  liga a pedido e desliga ao fim de 60 s). Versão no `manifest.json`. Testes em `tests/ha`.
  Sem energia (PC desligado) fica indisponível (`async_track_unavailable`) e volta a ligar
  sozinho ao primeiro anúncio (`Sp110eDevice.reconnect`, no máximo a cada 15 s); a entrada
  carrega mesmo com o controlador desligado (não usa `ConfigEntryNotReady`). A configuração nunca
  espera pela ligação (primeira ligação em segundo plano) e cada operação Bluetooth tem tempo
  limite (`OPERATION_TIMEOUT`): uma escrita sem resposta prendeu o arranque do HA durante dias.
- A mesma integração (domínio `sp110e`, que **nunca muda**) serve as luzes do PC (0.3.0 + app 0.9.0):
  `pc.py` (comandos WebSocket `sp110e/pc/connect` e `sp110e/pc/state`) e `pc_light.py`; na app,
  `Core/HomeAssistant/HaPcShare.cs`. Entrada com `data.kind = "pc"`; a identidade é o nome do PC, igual no
  Windows e no Linux. Só gráfica e memórias, desligado por omissão, e ligar nunca envia nada ao
  hardware. O atributo `pine3_pc` esconde estas luzes da lista de entidades da app. O HACS só aceita
  uma integração por repositório: não criar outra pasta em `custom_components`.
- O Bluetooth direto foi retirado da app (0.2.0): neste PC o Windows não lê os serviços GATT do
  SP110E (dois adaptadores, app e Chrome); o HA (Linux) e o iPhone leem `FFE0/FFE1` sem problemas.

## Comandos
```bash
dotnet test tests/Pine3LightControl.Tests        # corre em Linux
dotnet build src/Pine3LightControl                # compila o WPF em Linux (EnableWindowsTargeting)
./build-linux.sh                                  # .deb e .tar.gz da versão Linux
build.bat                                         # Windows: testes + publish + instalador
python -m unittest discover -s tests/ha           # integração HA (os testes de device.py precisam de bleak)
```
