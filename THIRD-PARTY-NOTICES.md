# Componentes de terceiros

O Sinal IPTV Player é distribuído sob a [GPL-3.0](LICENSE). O programa usa os componentes abaixo, cada um
com a sua licença. Os textos das licenças estão na pasta [`licencas/`](licencas), que também vai junto do
programa instalado e do zip.

| Componente | Versão | Licença | Código-fonte |
|---|---|---|---|
| LibVLC (motor de vídeo do VLC, pacote `VideoLAN.LibVLC.Windows`) | 3.0.24 | LGPL-2.1 ou posterior; parte dos módulos (`plugins\`) é GPL-2.0 ou posterior | <https://code.videolan.org/videolan/vlc> (tag `3.0.24`) · <https://download.videolan.org/pub/videolan/vlc/3.0.24/> |
| LibVLCSharp e LibVLCSharp.WPF | 3.10.2 | LGPL-2.1 ou posterior | <https://code.videolan.org/videolan/LibVLCSharp> (tag `3.10.2`) |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | <https://github.com/CommunityToolkit/dotnet> |
| .NET e WPF (vão junto no instalador e no zip) | 10 | MIT | <https://github.com/dotnet/runtime> · <https://github.com/dotnet/wpf> |

## Sobre o VLC

- O motor do VLC fica em arquivos separados (`libvlc\win-x64\`), carregados pelo programa na hora de tocar.
  Quem quiser pode trocá-los por outra versão compatível do LibVLC.
- O VLC e os módulos dele são obra do projeto VideoLAN e dos seus colaboradores (<https://www.videolan.org>).
  Este projeto não tem ligação com o VideoLAN.
- O código-fonte exato da versão 3.0.24 está nos endereços da tabela. Se algum deles sair do ar, abra uma
  issue neste repositório pedindo uma cópia.

## Textos das licenças

| Arquivo | Licença |
|---|---|
| [`LICENSE`](LICENSE) | GPL-3.0 (o Sinal) |
| [`licencas/LGPL-2.1.txt`](licencas/LGPL-2.1.txt) | LGPL-2.1 (LibVLC, LibVLCSharp) |
| [`licencas/GPL-2.0.txt`](licencas/GPL-2.0.txt) | GPL-2.0 (módulos do VLC) |
| [`licencas/MIT-CommunityToolkit.txt`](licencas/MIT-CommunityToolkit.txt) | MIT (CommunityToolkit.Mvvm) |
| [`licencas/MIT-dotnet.txt`](licencas/MIT-dotnet.txt) | MIT (.NET e WPF) |

Os avisos de terceiros do próprio .NET estão em
<https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT>.
