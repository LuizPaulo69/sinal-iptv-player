# Versões

As notas de cada Release saem daqui: o fluxo de publicação copia a seção da versão marcada.

## [0.5.0] — 01/12/2026

### Novo

- **Configurações**, no menu da conta ou com Ctrl+,. Elas abrem numa janela própria, e o canal continua
  tocando atrás. Cada mudança vale na hora, sem botão de salvar.
  - **Reprodução:**
    - memória antes de tocar, de 1 a 10 s, para internet instável;
    - decodificação pela placa de vídeo ou pelo processador;
    - saída de som;
    - idioma preferido do áudio e das legendas;
    - abrir no último canal assistido;
    - próximo episódio sozinho, que pode ser desligado.
  - **Guia:** ajuste do horário da programação, de meia em meia hora, para provedores que mandam o guia
    adiantado ou atrasado.
  - **Categorias:** esconder as categorias que você não quer ver, de canais, filmes e séries. Elas saem da
    lista e da busca. Também dá para esconder pelo clique direito numa categoria, e um link embaixo da
    lista traz de volta.
  - **Conta:** servidor, situação, vencimento, telas e formatos.
  - **Dados e histórico:**
    - apagar os últimos assistidos e o progresso de filmes e séries;
    - limpar as capas e os logos guardados;
    - abrir a pasta do app e a dos logs.
  - **Atalhos do teclado** e **Sobre**.
- **Aviso de versão nova:** uma vez por dia o app pergunta ao GitHub qual é a versão mais nova e avisa no
  menu da conta. Nada sobre você ou a sua conta é enviado, e dá para desligar.

### Corrigido

- Um perfil editado à mão e salvo com o marcador UTF-8 (como faz o Bloco de Notas) era descartado ao abrir.

## [0.4.0] — 01/12/2026

Primeira versão pública.

### Novo

- **Filmes e séries.** Abas Ao vivo, Filmes e Séries no topo, com o catálogo de filmes e séries do Xtream
  guardado no computador. Ele abre na hora e é atualizado a cada 12 horas.
- **Grade de capas** com milhares de títulos sem travar, e uma página para cada título: sinopse, ano,
  duração, gênero, nota, direção, elenco, trailer, temporadas e episódios.
- **Continuar de onde parou**, nos filmes e nos episódios, e a lista **Continuar assistindo**.
- **Favoritos** de filmes e séries.
- **Próximo episódio** sozinho no fim de cada episódio, com contagem e o botão **Assistir agora**.
- **Player de filmes:**
  - barra de tempo;
  - pausar, voltar 10 s e avançar 30 s;
  - áudio, legenda e tela cheia;
  - a faixa de áudio fica lembrada por título;
  - se a conexão cai, reabre no mesmo ponto.
- **Atalhos:** espaço (pausar), ← → (10 s), N (próximo episódio) e Esc (voltar).
- **Instalador e zip** com tudo dentro, inclusive o .NET.

## [0.3.1] — 28/11/2026

### Corrigido

- Menus e dicas dos botões de ícone apareciam com quadradinhos no lugar das letras.

## [0.3.0] — 28/11/2026

### Novo

- **Guia de programação:**
  - o programa de agora em cada canal, com quanto falta;
  - a grade do canal aberto, de hoje e amanhã;
  - o guia vem do XMLTV do provedor, com reserva pelo próprio painel.
- **Cara nova:** identidade visual **Sinal**, tema escuro, barra de título própria e ícone.

## [0.2.0] — 28/11/2026

### Novo

- **Busca** em todos os canais.
- **Favoritos** e últimos assistidos.
- **Logos** dos canais.
- **Lista guardada** no computador, que abre na hora.
- **Tela cheia**, com troca de canal pelas setas.
- **Escolha de áudio e legenda.**
- **Reconexão sozinha** quando a transmissão cai ou congela.

## [0.1.0] — 28/11/2026

### Novo

- Login Xtream Codes; colar o link M3U do provedor também preenche o login.
- Canais ao vivo por categoria, tocados pelo motor do VLC.
- Se um canal falha em MPEG-TS, o app tenta HLS sozinho.
- Avisos que dizem por que um canal não abriu.
