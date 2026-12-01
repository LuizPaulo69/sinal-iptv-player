# Plano — Sinal IPTV Player

Player de IPTV para Windows. Começou como player de uso pessoal, no lugar do IPTVnator (plano aprovado em
27/11/2026), e virou código aberto (GPL-3.0) na versão 0.4.0. Este documento ficou como registro das
decisões e do que cada etapa ensinou.

## Por que um app novo

O IPTVnator incomodava em três pontos:

1. **Canais que não tocam.** Ele toca o vídeo com o player do navegador (Electron), que não abre
   H.265/HEVC, áudio AC3 nem MPEG-TS cru. O erro que aparece é *"The media could not be loaded,
   either because the server or network failed or because the format is not supported"*.
2. **Trava e não carrega os canais.** Ele baixa a lista inteira do Xtream a cada abertura e monta tudo
   na tela de uma vez.
3. **Bagunçado.**

## Decisões

| Assunto | Decisão |
|---|---|
| Plataforma | Só Windows (PC) |
| Tipo de lista | Xtream Codes (servidor, usuário e senha). Colar o link M3U do provedor também preenche o login. |
| Tecnologia | C# com .NET 10 e WPF, vídeo pelo motor do VLC (LibVLCSharp + LibVLC 3.0) |
| Código | Aberto no GitHub (GPL-3.0) desde a versão 0.4.0; antes, repositório privado |
| Filmes e séries | Etapa 4, no mesmo app: abas Ao vivo, Filmes e Séries no topo |

**Por que o VLC:** toca praticamente qualquer formato que o servidor mandar (H.264, H.265, MPEG-2,
AC3, E-AC3, MP2, TS, HLS…), que é justamente o ponto fraco do IPTVnator.

**Por que não travar:** a lista de canais fica guardada no computador e aparece na hora; a versão nova
é baixada em segundo plano (desde a Etapa 2; na Etapa 1 a lista era pedida por categoria). A tela monta
só as linhas visíveis (lista virtualizada), e o player roda numa fila em segundo plano, então um canal
travado não congela a janela.

## Etapas

Cada etapa vira um PR. O autor testa, diz "Aprovado", e só então vem o merge. A etapa seguinte só começa
quando o autor mandar.

1. **Base.** Login do Xtream (servidor, usuário e senha), categorias de canais ao vivo, clique no
   canal para tocar. **Teste:** abrir os canais que dão erro no IPTVnator.
2. **Organização.** Busca, favoritos, últimos assistidos, logos e a lista guardada no computador
   (abre na hora e atualiza por trás). No player: tela cheia, troca de canal pelas setas, escolha de
   áudio e legenda, e reconexão sozinha quando o stream cai.
3. **Guia de programação e cara nova.** O que está passando agora e o que vem depois em cada canal, e a
   grade completa do canal aberto, vinda do próprio Xtream. A pedido do autor (28/11/2026), a mesma etapa
   traz a tela redesenhada, mais moderna e limpa, com identidade visual e ícone próprios (o ícone saiu
   da Etapa 5). A identidade sai de três direções que o autor escolheu ou misturou.
4. **Filmes e séries.** O catálogo de VOD do Xtream: capa, sinopse, temporadas, episódios e
   "continuar de onde parei". Entrou também: busca, favoritos e "Continuar assistindo" de filmes e séries,
   o próximo episódio sozinho no fim de cada episódio, e o trailer (abre no navegador).
5. **Acabamento.** Tela de configurações: memória antes de tocar (o buffer), decodificação, saída de som,
   idioma do áudio e das legendas, abrir no último canal, próximo episódio sozinho, ajuste do horário do
   guia, categorias escondidas, dados da conta, histórico, atalhos e o aviso de versão nova. O atalho na área
   de trabalho e o programa que abre com dois cliques vieram antes, com o instalador da versão 0.4.0.

## Situação

As etapas 1 a 4 foram feitas num repositório privado. O histórico público começa na versão 0.4.0.

| Etapa | Situação |
|---|---|
| 1. Base | Concluída em 28/11/2026 (versão 0.1.0) |
| 2. Organização | Concluída em 28/11/2026 (versão 0.2.0) |
| 3. Guia e cara nova | Concluída em 28/11/2026 (versões 0.3.0 e 0.3.1). Identidade: direção A, nome "Sinal IPTV Player" |
| 4. Filmes e séries | Concluída em 01/12/2026 (versão 0.4.0) |
| Código aberto | Concluído em 01/12/2026: GPL-3.0, instalador, zip e Release em <https://github.com/LuizPaulo69/sinal-iptv-player> |
| 5. Acabamento | Concluída em 01/12/2026 (versão 0.5.0) |

## O que a Etapa 1 ensinou (vale para as próximas)

- **Saída de som:** a saída padrão do VLC no Windows (WASAPI) levava de 650 a 850 ms para fechar a
  cada troca de canal. Com `--aout=directsound`, leva cerca de 100 ms, e trocar de canal ficou em
  ~0,45 s no servidor local. Se aparecer problema de som em algum aparelho, essa é a primeira chave a
  rever (dá para testar outras com a variável `IPTVPLAYER_VLC_ARGS`).
- **Barra de progresso animada do tema do Windows 11:** trava a janela por 100 a 180 ms a cada ciclo.
  O app usa no lugar os três pontinhos de `Views/LoadingDots.xaml`.
- **Esconder a área de vídeo** com um canal na tela também trava a janela por um instante, porque o
  Windows espera a janela do VLC responder. Por isso, ao zapear, a área de vídeo fica visível e o
  progresso aparece na barra de baixo.
- **Buffer:** 2 s (`network-caching`), um meio-termo entre aguentar oscilação do servidor e zapear
  rápido. Na Etapa 5 virou a opção "Memória antes de tocar" (1, 2, 5 ou 10 s).
- **Formato:** o app pede MPEG-TS (`.ts`) e só usa HLS (`.m3u8`) quando a conta não permite TS.
  **Mas** no teste com um provedor de verdade (28/11/2026), vários canais
  responderam 404 no `.ts`. O IPTVnator pede sempre `.m3u8`, e há provedores que só servem certos
  canais assim. Por isso, se um canal falha antes da primeira imagem, o app tenta o outro formato uma
  vez e lembra, por canal, o que funcionou (por enquanto só durante a sessão; a Etapa 2 grava em disco).
  No reteste, todo canal que falhou recebeu 404 **nos dois formatos**: era o provedor, que deixa no ar só
  algumas versões de cada canal (por exemplo, a HD abre e a FHD não). A troca de formato continua valendo
  para provedores que servem certos canais só em HLS.
- **Nome do canal não garante a resolução:** um canal chamado "4K" chegou em 1920×1080. A barra do player
  mostra o formato e a resolução reais.
- **Motivo do erro:** o VLC não diz por que um canal falhou, mas escreve no log dele ("HTTP 404 error",
  "cannot connect to …"). O app lê essas linhas (`Core/VlcLog.cs`) e mostra a causa: 404 = fora do ar,
  401/403 = recusado (limite de telas ou bloqueio), sem conexão = servidor do canal não respondeu.
- **Provedor real:** canais podem redirecionar para servidores de distribuição que às vezes não respondem
  (o VLC desiste sozinho só depois de uns 21 s). O app avisa "o servidor está demorando" aos 6 s e desiste
  aos 15 s.
- **Clique duplo:** o primeiro clique já abre o canal (depois de 300 ms); o segundo não abre de novo
  se o canal começou há menos de 1,5 s, para não gastar uma segunda conexão com o provedor.

## O que a Etapa 2 ensinou

- **Lista inteira num pedido só:** `get_live_streams` sem categoria traz todos os canais (o painel de teste
  manda 5000 em ~0,7 s). Se o painel recusar ou demorar, o app pede categoria por categoria. A lista fica
  em `contas\<código>\lista.json` e aparece na hora na abertura seguinte.
- **Comparar antes de remontar:** quando a lista nova chega igual à da tela (o caso comum logo depois de
  abrir), o app não remonta nada, senão a lista que a pessoa está rolando voltaria para o topo. A
  comparação usa uma "impressão digital" do catálogo (`Catalog.Fingerprint`).
- **Rede fora da tela:** o primeiro pedido de rede de uma sessão também prepara toda a parte de HTTP do
  .NET; feito na tela, congelava a janela. Login, lista e logos rodam em segundo plano.
- **Botões por cima do vídeo:** o vídeo do VLC é uma janela nativa, que cobre qualquer coisa desenhada em
  cima. O `VideoView` do LibVLCSharp aceita um conteúdo que ele desenha numa janela transparente por cima
  e mantém no lugar. É ali que ficam o clique duplo, o aviso de troca de canal e a barra da tela cheia.
  Essa janela é marcada para nunca ativar (`WS_EX_NOACTIVATE`), assim o teclado continua na janela
  principal. O fundo dela é preto com opacidade 1/255: invisível, mas recebe o mouse.
- **Canal congelado:** o servidor pode parar de mandar sem fechar a conexão, e o VLC fica esperando. O app
  observa o relógio do player (`TimeChanged`): parado há 8 s com o canal no ar = reconectar.
- **Reconexão:** até 4 tentativas, esperando 1, 2, 4 e 8 s (o provedor pode ainda contar a conexão morta
  como tela em uso). Erros durante uma reconexão contam como nova tentativa, não como canal fora do ar.
- **Logos:** no máximo 6 downloads ao mesmo tempo, imagem decodificada pequena e fora da tela, 800 na
  memória, cache em disco, e logo quebrado não é pedido de novo por 3 dias. Rolar 5000 canais não trava.
- **Formato e áudio por canal:** o que funcionou fica no `perfil.json`; o áudio é lembrado pelo nome que o
  VLC dá à faixa ("Track 2 - [English]") e volta sozinho quando o canal abre.

## O que a Etapa 3 ensinou

- **Guia de programação:** o XMLTV do provedor pode ter centenas de megabytes. O app baixa para um arquivo
  temporário, lê em fluxo (um programa por vez) e guarda só os canais da lista, de 6 horas atrás até 3 dias à
  frente, num arquivo compacto: cada título uma vez e as descrições lidas só quando alguém pede. No painel de
  teste (320 mil programas de 4.578 canais): pronto em 3,9 s, 12 MB na memória, arquivo de 53 MB, aberto do disco
  em 67 ms, e o "agora e depois" dos 5 mil canais sai em 5 ms.
- **Casar canal com o guia:** primeiro pelo `epg_channel_id`; quando ele falta ou não existe no guia, pelo nome
  sem as marcas de qualidade ("BR: Canal FHD" vira "canal"). Nomes repetidos no guia não casam, para não mostrar
  a programação de outro canal.
- **Reserva:** canais que o XMLTV não tem pedem a programação ao painel (`get_simple_data_table`, e
  `get_short_epg` se aquele vier vazio) quando são abertos. Os títulos vêm em base64 e os horários em timestamp;
  quando só vem o texto, o fuso do painel sai do `server_info` do login.
- **Um arquivo por versão do guia:** quem ainda está lendo descrições do guia antigo não pode ler do arquivo
  novo, por isso cada download gera `guia-<instante>.bin` e o anterior é apagado depois.
- **Barra de título própria:** `WindowChrome` deixa o topo da janela com a cara do app sem perder arrastar,
  encaixar nas bordas e o clique duplo para maximizar. Na tela cheia ele sai (senão a janela não cobre a barra
  de tarefas), e maximizada a janela ganha uma margem do tamanho da borda invisível, senão as beiradas somem.
- **Cor de destaque do Windows:** os controles prontos do tema escuro usam a cor que a pessoa escolheu no
  Windows. A caixa de marcar, os campos, a barra de volume e as linhas das listas têm modelo próprio, para o
  azul do Sinal valer em qualquer computador.
- **Controles por cima do vídeo:** o degradê atrás dos botões não recebe o mouse; se recebesse, um ponteiro
  parado na parte de baixo da tela cheia deixava a barra aparecendo para sempre.
- **Lista que rola por item:** a lista da programação rola por pixel (`CanContentScroll=False`), senão a conta
  para pôr o programa de agora no topo jogava a lista para o dia seguinte.
- **Ícone:** sai do mesmo desenho do símbolo (`tools/gerar-icone.ps1`), em 10 tamanhos de 16 a 256 px.

## O que a Etapa 4 ensinou

- **Catálogo inteiro num pedido só, como os canais:** `get_vod_streams` e `get_series` sem categoria trazem tudo
  (no painel de teste, 2.440 filmes em ~290 ms e 300 séries em ~215 ms). Se o painel recusar, demorar ou mandar a
  lista vazia, o app pede categoria por categoria. Cada catálogo fica em `contas\<código>\filmes.json` e
  `series.json`, aparece na hora e é baixado de novo quando passa de 12 horas.
- **Um filme em várias categorias:** painéis novos mandam `category_ids` além do `category_id`. O app usa os
  dois, senão "Lançamentos" e coleções parecidas aparecem vazias.
- **Painéis mandam formatos diferentes:** `get_vod_info` pode vir com `info` como lista vazia (filme sem
  detalhes; a extensão do arquivo sai então do `movie_data`), e os episódios de `get_series_info` chegam de
  três jeitos: um objeto por temporada, uma lista por temporada ou uma lista só com o número da temporada em
  cada episódio. O título "Série - S01E03 - Título" vira só "Título".
- **Grade de capas:** é uma lista de linhas, com quantas capas couberem na largura, e só as linhas na tela
  são montadas. As capas são decodificadas com 360 px de altura, 300 ficam na memória e até 300 MB no disco
  (`capas\`). A grade não volta para o topo quando o progresso de um filme muda.
- **Continuar de onde parou:** o VLC abre o arquivo já na posição salva (`:start-time`). A posição é gravada a
  cada 15 s e ao pausar, voltar ou fechar o app. Menos de 1 minuto não conta (abre do começo), e os últimos
  2 minutos (ou 5%, nos longos) contam como assistido.
- **"Terminou" que não terminou:** o VLC avisa fim de arquivo também quando a conexão fecha antes da hora.
  Se faltam mais de 30 s, o app trata como queda e reabre na mesma posição (até 3 vezes).
- **Séries em "Continuar assistindo":** a série aparece com o episódio seguinte depois de um episódio
  terminado (como nos serviços de streaming) e sai da lista quando o último episódio é assistido. Uma
  espiada de segundos não coloca a série na lista.
- **Um player só:** abrir um filme para o canal ao vivo, e voltar de um filme para o player antes de esconder
  o vídeo (esconder com o VLC desenhando congela a janela, como na Etapa 1).
- **Barra de tempo:** ela pula para o ponto clicado e marca o clique como tratado; por isso o app escuta
  também os cliques já tratados (`AddHandler(..., handledEventsToo: true)`), senão o clique às vezes voltava
  para a posição antiga.
- **Texto preto em botão com modelo próprio:** um botão com modelo próprio ainda recebe a cor de texto do
  tema clássico do Windows (preta) se o estilo não disser outra. As capas e os episódios definem a cor.


## O que a Etapa 5 ensinou

- **Uma janela própria para as configurações:** o vídeo do VLC é uma janela nativa que cobriria uma página
  desenhada por cima dele, e esconder o vídeo com um canal tocando congela a tela (Etapa 1). Numa janela
  separada, o canal continua tocando atrás. Aberta com `ShowDialog`, o WPF desliga as outras janelas do app
  enquanto ela está aberta, inclusive a camada sobre o vídeo, então um clique duplo no vídeo não muda nada
  por trás.
- **Opções por canal, sem reiniciar o VLC:** a memória (`:network-caching`), a decodificação
  (`:avcodec-hw=none`) e os idiomas (`:audio-language`, `:sub-language`) vão junto de cada canal ou vídeo
  aberto. Por isso valem a partir do próximo, sem fechar nada. A saída de som (`--aout`) só é escolhida
  quando o VLC começa, e vale na próxima vez que o app abrir.
- **Legendas:** quando há um idioma preferido, o VLC só liga sozinho a legenda nesse idioma. "Desligadas" usa
  isso com o idioma `none`, que nenhuma faixa tem: nem a legenda que o arquivo marca como padrão aparece.
  "Padrão" não manda nada e deixa o arquivo decidir (as falas em outra língua, por exemplo).
- **Faixa escolhida vence o idioma:** a faixa de áudio que a pessoa escolheu num canal ou filme continua
  valendo para ele; o idioma preferido decide só onde não houve escolha.
- **Ajuste do guia na leitura:** o guia salvo no disco fica como o provedor mandou, e o ajuste é somado ao
  ler (`TvGuide.WithShift`, que reaproveita o mesmo guia). Mudar o ajuste não baixa nada de novo, e o
  programa de agora, as linhas e a grade mudam na hora. A programação pedida ao painel recebe o mesmo
  ajuste. O ajuste fica no perfil da conta, porque corrige o guia daquele provedor.
- **Categoria escondida:** sai da lista ao lado e da busca. Um canal que também está numa categoria visível
  continua aparecendo. Favoritos, últimos assistidos e "Continuar assistindo" não mudam, porque foram
  escolhas da própria pessoa. Um link embaixo da lista diz quantas estão escondidas e traz de volta.
- **Abrir no último canal sem atrasar a abertura:** tocar o canal no mesmo instante em que a tela é montada
  somava uns 100 ms à abertura. Agora ele começa quando a tela termina de aparecer (`ApplicationIdle`), e a
  abertura medida ficou igual à de antes (de 350 a 430 ms, com a lista de 5 mil canais do disco).
- **Versão nova:** a pergunta ao GitHub leva só o nome do programa e a versão (o GitHub recusa pedidos sem
  User-Agent) e traz só o número e a página da versão. A resposta fica salva, então o aviso continua
  aparecendo sem internet até o app ser atualizado. O autoteste nunca pergunta ao GitHub de verdade: o painel
  de teste tem um GitHub de mentira que sempre diz 9.9.9.
- **Marcador UTF-8 (BOM):** o leitor de JSON do .NET recusa um arquivo que começa com ele, e o Bloco de Notas
  pode salvar assim. Um `configuracoes.json` ou `perfil.json` editado à mão voltava ao de fábrica; agora o
  marcador é ignorado ao ler.
- **Foto do teste:** a captura da janela principal inclui as janelas que pertencem a ela (a camada sobre o
  vídeo). A janela de configurações também pertence a ela, e foi deixada de fora dessa captura.

## Código aberto (versão 0.4.0)

- **Licença GPL-3.0:** o pacote do VLC para Windows traz módulos GPL-2.0 ou posterior (por exemplo, o
  codificador x264), então o programa distribuído junto precisa de licença compatível com a GPL. O LibVLC e
  o LibVLCSharp são LGPL-2.1. Os textos e os endereços do código-fonte de cada componente estão em
  `THIRD-PARTY-NOTICES.md` e `licencas\`, que vão junto do programa.
- **Instalador sem administrador:** o Inno Setup instala só para a pessoa, em `%LOCALAPPDATA%\Programs`, com
  o .NET dentro. Quem baixa não precisa instalar mais nada. O instalador tem ~71 MB e o zip ~106 MB; quase
  tudo é o motor do VLC e o .NET.
- **Sem assinatura digital:** o Windows mostra o aviso do SmartScreen na primeira vez. O README e as notas
  de cada versão explicam o "Executar assim mesmo", e cada versão publica as somas SHA-256.
- **Actions só com o repositório público:** os fluxos de CI e de Release têm a condição
  `github.event.repository.private == false`, porque em repositório privado os minutos são cobrados.
- **Logs:** o log nunca tem usuário nem senha, mas tem o endereço do provedor e nomes de canais. O README e
  o modelo de issue pedem para apagar isso antes de postar.
