# Genisis

Gravador de replay estilo Medal: fica gravando em segundo plano e, quando você aperta **F8**, salva os últimos 60 segundos em MP4.

## Como usar

1. Abra o `Genisis.exe`. A janela aparece e a gravação já começa. O ícone fica perto do relógio.
2. Jogue normalmente. Aperte **F8** para salvar um clipe. O jogo continua recebendo a tecla.
3. Os clipes vão para `Vídeos\Genisis` (ou em `Vídeos\Clipador`, se essa pasta já existir). Na **Biblioteca** você assiste, copia (para colar no Discord) ou exclui.

Fechar a janela não para a gravação: ela continua na bandeja usando cerca de 7 MB. Para parar de vez, use **Sair** no menu do ícone.

Linha de comando:
- `Genisis.exe --save` salva um clipe. Serve para Stream Deck ou macros.
- `Genisis.exe --tray` inicia sem abrir a janela. É o modo usado pelo "Iniciar com o Windows".

## Por que não pesa no jogo

- A tela é capturada pela própria placa de vídeo (Desktop Duplication).
- A conversão de cor e a compressão também acontecem na GPU, no bloco de vídeo dedicado: Quick Sync na Intel, NVENC na NVIDIA ou AMF na AMD.
- Nenhum quadro passa pelo processador nem pela RAM.
- Neste notebook, a tela interna é gravada pela Intel Iris Xe. A RTX 3050 fica 100% livre para o jogo.
- O buffer fica em disco, em pedaços de 2 s, e não na RAM.
- Salvar um clipe só junta esses pedaços, sem recomprimir, e leva cerca de 1 s.

Medido nesta máquina (1080p, 144 fps, HEVC 4:4:4):

| | RAM | CPU (16 threads) |
|---|---|---|
| Genisis (janela fechada) | ~7 MB em uso | 0,04 % |
| Genisis (janela aberta) | ~50 MB | 0,3 % |
| ffmpeg (captura + encoder) | ~250 MB (*) | ~2,5 % |

(*) Quase tudo são superfícies de vídeo da GPU Intel, que usa a RAM do sistema como memória de vídeo. Na NVIDIA, o mesmo processo usa ~126 MB.

## Fidelidade (medida, não estimada)

Cada teste comparou o clipe gravado com uma cópia sem perdas do mesmo quadro.

- **Taxa de quadros:** igual à do monitor (144 Hz).
- **Quadros perdidos:** nenhum quadro real se perdeu em conteúdo de 144 fps (1440 de 1440 quadros únicos em 10 s).
- **Cor:** BT.709 conferida por medição. A interpretação errada (BT.601) dá 30 dB, contra 42 dB da correta.
- **4:4:4 contra 4:2:0:** com cor completa, o texto e o HUD coloridos ficam nítidos. No mesmo QP 15, o 4:4:4 dá 43,4 dB / SSIM 0,95, e o 4:2:0 dá 38,5 dB / SSIM 0,76.
- **10-bit:** sobe o vermelho e o azul saturados de ~41,8 para 43–45 dB, sem aumentar o arquivo.
- **Sincronia de áudio:** foi medida com flash e bipe a cada segundo. O áudio fica dentro de cerca de 20–40 ms da imagem, abaixo do que dá para perceber. Já há uma compensação de 20 ms para a latência do loopback.

Níveis de QP (4:4:4, conteúdo em movimento):

| QP | PSNR | Uso |
|---|---|---|
| 12 | 43,9 dB | ultra |
| 15 | 43,4 dB | padrão: visualmente idêntico |
| 18 | 42,8 dB | arquivos ~20 % menores |
| 22 | 42,2 dB | econômico |

Abaixo do QP 15 o ganho é pequeno. Nesse ponto o limite passa a ser a conversão de cor em 8 bits, e não a compressão. Para ir além, use o 10-bit.

## Identidade

- **Nome e logo:** a logo fica em `assets\genisis-mark.png`, com fundo transparente e sem o texto. O texto da logo está separado em `assets\genisis-wordmark.png`. O ícone do exe é `assets\genisis.ico`, que o `build.ps1` usa automaticamente. Para refazer o ícone depois de trocar a logo, rode `Genisis.exe --export-icon=assets\genisis.ico`.
- **Fonte:** Space Grotesk (licença OFL), na pasta `fonts\`. Sem essa pasta, o app usa a Segoe UI. Tempos, durações e contadores usam números de largura fixa.
- **O que não mudou de nome:** `clipador.ini`, a pasta `buffer` e o log continuam com os mesmos nomes, então suas configurações não se perdem. Se você tinha "Iniciar com o Windows" ligado, ele passa para o Genisis.exe na primeira vez que o app abre.

## Interface

- **Visual:** vidro escuro e neutro, no estilo Mica do Windows 11. O fundo é o seu papel de parede desfocado, calculado uma vez quando a janela para de se mover, então não custa nada parada. Dá para desligar em **Aparência → Vidro translúcido**.
- **Barra superior:** mostra o estado do buffer (ativo, em espera ou pausado), o jogo ou a tela, a resolução, o fps e o atalho.
- **Biblioteca:**
  - Filtros: Todos, Últimas 24h e um filtro por jogo, além da busca.
  - Cada clipe mostra a duração, a data, o jogo e a resolução.
  - **Passe o mouse sobre a capa** para ver o clipe do início ao fim.
  - Clique duplo assiste **dentro do app**: player próprio (abre até HEVC 4:4:4 10-bit, que os players do Windows não abrem), com som, barra para pular, volume e quadro a quadro. Atalhos: Espaço/K pausa, ←/→ pulam 5 s, vírgula/ponto andam um quadro, M tira o som, Esc fecha.
- **Clicar num clipe** abre o editor com:
  - tira de quadros, forma de onda e alças para marcar o trecho;
  - **Cortar e exportar**, sem recomprimir e sem perder qualidade, com o início ajustado ao quadro-chave mais próximo (no máximo 2 s antes);
  - renomear (clique no nome), Copiar, Abrir pasta e Excluir (vai para a lixeira).
- **Nome dos clipes:** usa o jogo, por exemplo `Minecraft_2026-12-10_19-20-55.mp4`. É a janela gravada ou o app que estava em primeiro plano quando você apertou o atalho.

## Gravação completa (F9)

Além dos clipes, dá para gravar tudo do início ao fim: aperte **F9** (ou **Gravar** na barra lateral, ou no menu da bandeja) para começar e de novo para parar.
- Grava o mesmo que o buffer está capturando (a tela ou a janela escolhida), com a mesma qualidade e fps. Não abre uma segunda captura, então não pesa mais no jogo.
- O buffer continua funcionando: F8 salva clipes normalmente durante a gravação.
- Um som sobe ao começar e desce ao parar. Durante a gravação, o topo da janela mostra o tempo e o tamanho.
- O vídeo vai para a pasta dos clipes como `<Jogo>_<data>_gravacao.mp4` e aparece no filtro **Gravações** da biblioteca.
- Pausar o buffer, mudar uma configuração de vídeo ou sair do Genisis encerra a gravação e salva o que já foi gravado.
- Ocupa o mesmo espaço do buffer por minuto (com QP baixo e 4:4:4, pode passar de 1 GB por minuto). A tecla muda em **Configurações → Tecla de gravar** ou `record_hotkey` no `clipador.ini`.

## Gravar só a janela de um jogo

Em **Captura → O que gravar**, escolha um app na lista "Só a janela de um app".
- Por padrão ele recorta a tela na posição da janela (mesma captura da tela inteira, até 144+ fps). O que ficar por cima da janela também aparece no vídeo.
- `window_capture=wgc` no `clipador.ini` usa a captura de janelas do Windows: grava mesmo com outra janela por cima, mas o Windows limita a **60 fps** (medido num painel de 144 Hz).
- Se a janela mudar de lugar ou de tamanho, a gravação reinicia no novo recorte (o buffer recomeça).
- O app é lembrado pelo nome do executável (ex.: `javaw.exe`). Se ele estiver fechado, o Genisis fica "Aguardando" e começa a gravar sozinho quando a janela abrir.
- Quando o app fecha, o Genisis volta a esperar. O buffer do que foi gravado continua salvável até ele abrir de novo.
- Jogos em tela cheia **exclusiva** podem sair pretos neste modo: use tela cheia sem bordas ou grave a tela inteira.

## Configurações

Tudo pode ser ajustado na janela (**Configurações** e **Aparência**) ou em `clipador.ini`. Na janela, cada mudança vale na hora, sem botão de aplicar: as de vídeo reiniciam a gravação (o buffer recomeça) uns instantes depois da última alteração; tecla e pasta dos clipes não reiniciam nada.
- **Monitor:** qual tela gravar.
- **FPS:** Auto, 60, 120, 144, 165 ou 240.
- **Qualidade (QP):** quanto menor, mais fiel e maior o arquivo.
- **Cor:** 4:4:4, 4:4:4 10-bit ou 4:2:0.
- **Codec:** HEVC (melhor) ou H.264 (abre em qualquer app, inclusive no Discord).
- **Duração do clipe:** de 10 s a 5 min.
- **Tecla de atalho.**
- **Opções:** áudio do PC, cursor e pasta dos clipes.
- **Aparência:** cor de destaque (8 prontas ou qualquer uma), intensidade do glow, animações e aviso flutuante.

## Bom saber

- **HEVC 4:4:4:** abre no VLC, no mpv e no MPC-HC. No player do Windows, precisa da extensão HEVC e de uma GPU que decodifique 4:4:4 (RTX 30 e Intel Xe decodificam). Para mandar no Discord ou no WhatsApp, use H.264.
- **Disco:** o buffer escreve continuamente no disco, cerca de 5 a 15 MB/s em jogo. Use um SSD.
- **Mudanças na tela:** se o jogo trocar a resolução, em tela cheia exclusiva por exemplo, a captura reinicia sozinha e o buffer recomeça.
- **Aviso flutuante:** não aparece por cima de jogos em tela cheia exclusiva, só em modo janela sem bordas. O som de confirmação toca sempre.
- **Cursor:** o cursor do Windows vem desligado por padrão. O desenho de cursor do ffmpeg (ddagrab) põe um quadrado branco atrás de alguns cursores. A mira e os cursores que o próprio jogo desenha aparecem normalmente, porque fazem parte da imagem.
- **Log:** os erros ficam em `clipador.log`.

## Compilar

```powershell
.\build.ps1
```

Usa o compilador C# que já vem no Windows (.NET Framework 4.x). Não precisa instalar Visual Studio nem .NET SDK.

**FFmpeg:** o repositório não traz o `ffmpeg.exe` e o `ffprobe.exe`, porque passam do limite de tamanho do GitHub. Baixe o build "full" de [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) (testado com o FFmpeg 9.1) e coloque os dois exe na mesma pasta do `Genisis.exe`. O app usa esses primeiro; sem eles, procura um ffmpeg no PATH. O FFmpeg tem licença GPL própria.

Código-fonte em `src/`:
- `Recorder.cs`: captura, encoder, buffer e gravação completa.
- `Audio.cs`: loopback WASAPI e sincronia.
- `Display.cs`: mapeia cada monitor à sua GPU e acha a janela do jogo.
- `Player.cs`: player de clipes dentro do app.
- `Library.cs`: biblioteca de clipes.
- `MainForm.cs`, `Controls.cs`, `Theme.cs`, `Brand.cs` e `Toast.cs`: interface.
- `Sound.cs`: sons de clipe e de gravação.
- `Hotkey.cs`: teclas globais.
- `Config.cs`: configurações (`clipador.ini`, criado na primeira execução).

## Licença

O código do Genisis está sob a licença MIT (veja `LICENSE`). As fontes Space Grotesk estão sob a SIL Open Font License (`fonts/OFL.txt`). O FFmpeg, baixado à parte, tem licença própria (GPL).
