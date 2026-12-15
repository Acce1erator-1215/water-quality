# Water Quality para World of Warships

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · **Português (Brasil)** · [Español](README.es.md)

Compare as equipes, reveja o placar de uma batalha e confira o desempenho recente de um jogador. O aplicativo lê os replays do jogo sem precisar de outro programa.

⬇　**[Baixar para Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## Da escalação das equipes ao replay

**Primeiros passos** | **Batalhas e replays** | **Estatísticas**
:--- | :--- | :---
[Instalação e idioma](#install) | [Equipes](#teams) | [Carma](#karma) · [★ Batalhas de Clãs](#clan-battles)
[Configurações → Geral](#settings) | [Comparar equipes](#compare) | [Estatísticas](#stats)
[Aparência](#appearance) | [Histórico](#history) | [Geral](#overall)
[Ocultar barra lateral](#wide) | [Chat da batalha](#chat) | [Monitoramento](#tracker)
[Atualizações](#updates) | [Relatório](#report) | [Histórico compartilhado e dados locais](#data)

> Acompanhe uma batalha desde a escalação das equipes até o placar. Os nomes e resultados das imagens são fictícios.

<a name="teams"></a>

## 01　Avalie os adversários no início da batalha

Ao carregar a batalha, abra «Equipes». Os aliados ficam à esquerda e os adversários à direita. Compare navios da mesma classe e nível. A cor da linha indica o PR geral. Depois confira a experiência do jogador naquele navio. Clique na imagem para ampliar.

[![Equipes](screenshots/pt-br/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/teams.png)

> Captain_P tem 59,5% de vitórias na conta e 52,2% em 207 batalhas com o Yamato. Leve em conta o número de batalhas. Um traço indica que o dado não está disponível.

<a name="karma"></a>

### Equipes · Carma

O número ao lado do apelido é o carma, que reflete elogios e denúncias. Um traço indica ausência de dados. No histórico, o carma atual aparece em turquesa.

<a name="clan-battles"></a>

### ★ Batalhas de Clãs

Uma estrela dourada ★ ao lado do nome indica pelo menos uma Batalha de Clãs na temporada mais recente informada pelo servidor ou na anterior. A estrela também fica oculta quando as estatísticas são privadas ou estão indisponíveis.

A opção vem ativada. Para ocultar as estrelas e interromper as consultas, desative esta opção.

**Configurações → Aparência → Mesa da equipe → Marcar com ★ quem jogou Batalhas de Clãs**

A estrela dourada acompanha o tamanho da fonte do nome. Compare o espaço à esquerda de NorthBay na primeira linha dos aliados nas duas imagens da mesma equipe.

**Estrelas ativadas**

[![Estrelas ativadas](screenshots/pt-br/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/clan-stars-on.png)

**Estrelas desativadas**

[![Estrelas desativadas](screenshots/pt-br/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/clan-stars-off.png)

[↑ Índice](#guide)

<a name="wide"></a>

### Ocultar barra lateral

Oculte a barra lateral para ampliar as tabelas das equipes. Clique em ☰ no canto superior esquerdo para exibi-la novamente.

[![Ocultar barra lateral](screenshots/pt-br/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/wide.png)

<a name="compare"></a>

### Comparar equipes

Abra **Comparar equipes**. O gráfico superior ordena os jogadores pela taxa de vitórias. O inferior mostra a distribuição. À direita, confira quantos perfis são públicos antes de comparar médias, medianas e tipos de navio.

[![Comparar equipes](screenshots/pt-br/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/compare.png)

[↑ Índice](#guide)

<a name="install"></a>

## 02　Instalação e idioma

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. O arquivo já inclui o .NET. Clique com o botão direito e selecione Extrair Tudo.
2. Execute `水質檢測器.exe`. Em Configurações → Geral, selecione a pasta que contém `WorldOfWarships.exe` e confira o servidor.
3. Para manter a interface em português e ver os navios em inglês, escolha English na segunda lista. Com as abreviações, Vittorio Veneto aparece como V. Veneto. Confira a prévia e clique em Salvar.

[![Instalação e idioma](screenshots/pt-br/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/settings.png)

[↑ Índice](#guide)

<a name="settings"></a>

## 03　Configurações → Geral

**Iniciar o Water Quality junto com o World of Warships**

Detecta o jogo em segundo plano após você entrar no Windows, mesmo quando esta janela está fechada.

[![Iniciar o Water Quality junto com o World of Warships](screenshots/pt-br/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/start.png)

<a name="appearance"></a>

**Aparência**　Ajuste separadamente o tamanho dos nomes e dos dados.

[![Aparência](screenshots/pt-br/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/appearance.png)

**Plano de fundo**　Escolha a imagem e ajuste a transparência.

**Atualizações e ajuda**　Baixe e instale atualizações automaticamente

[↑ Índice](#guide)

<a name="history"></a>

## 04　Encontrar uma batalha

No Histórico, escolha a conta e pesquise por data, mapa ou navio. Abra o dia e selecione North. Clique em Mostrar na tela principal para comparar as equipes ou em Resultado da batalha para ver o placar. Exporte a batalha selecionada ou toda a lista filtrada em CSV.

[![Encontrar uma batalha](screenshots/pt-br/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/history.png)

Digite `North` para ver as duas batalhas nesse mapa entre as 12 da lista. Clique em × para limpar o filtro.

[![Histórico · North](screenshots/pt-br/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/filter.png)

Quando só há uma lista de jogadores, a consulta é feita em segundo plano. Acompanhe o progresso na parte de baixo da janela. Ao reabrir o aplicativo, a consulta continua de onde parou.

> Se faltar uma batalha, limpe os filtros e confira a conta, a pasta do jogo e os replays.

[↑ Índice](#guide)

<a name="chat"></a>

## 05　Releia o chat da batalha

Abra «Chat da batalha» e escolha o replay. Aos 00:22, Captain_B fala com a equipe. Aos 00:26, Captain_A responde apenas à divisão. O tempo conta a partir do início do replay. Só aparecem mensagens recebidas por quem gravou a partida.

[![Chat da batalha](screenshots/pt-br/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/chat.png)

[↑ Índice](#guide)

<a name="report"></a>

## 06　Entender o placar

Com o Yamato, Captain_A causou 123.456 de dano, afundou dois navios, abateu quatro aviões e ganhou 1.840 de XP base (BXP). O PR de 2.090 compara o desempenho nessa batalha com as referências do navio. O MC estima a contribuição com base nos resultados disponíveis.

[![Resultado da batalha · Colunas detalhadas](screenshots/pt-br/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/score.png)

> Um traço indica que faltam dados. Zero é um valor registrado. Para assistir à batalha no jogo, verifique se o arquivo .wowsreplay original ainda existe e se a versão do jogo é compatível.

[↑ Índice](#guide)

<a name="stats"></a>

## 07　Consultar um jogador

Estatísticas abre a aba Recentes. Selecione sua conta ou digite o apelido exato do jogador, escolha o servidor e clique em Buscar. Confira o nome no relatório. Altere o período ou abra a aba Geral para ver o histórico acumulado.

[![Consultar um jogador](screenshots/pt-br/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/recent.png)

> No exemplo, foram duas vitórias em três batalhas nos últimos sete dias, com dano médio de 103.456. A indicação 35/43 ao lado do PR significa que 35 das 43 batalhas entraram no cálculo. Perfis privados e registros ou replays incompletos podem deixar lacunas.

### Como ler as estatísticas

BXP significa XP base. Um traço indica que não há dados confirmados. Uma nova consulta mostra os dados públicos do momento da consulta.

<a name="overall"></a>

### Geral

Compare a taxa de vitórias e o número de batalhas solo e em Divisão. O gráfico de rosca mostra a distribuição por tipo de navio e as barras mostram as batalhas por nível.

[![Geral](screenshots/pt-br/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/overall.png)

[↑ Índice](#guide)

<a name="tracker"></a>

## 08　Acompanhar jogadores

Monitoramento conta aliados e adversários uma vez por batalha e exclui sua própria conta. Escolha o período, pesquise o nome, selecione a linha e clique em Acompanhar. Use o filtro para ver só os jogadores com estrela. Você encontrou Captain_B em sete batalhas.

[![Acompanhar jogadores](screenshots/pt-br/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/tracker.png)

[↑ Índice](#guide)

<a name="data"></a>

## 09　Histórico compartilhado e dados locais

O registro automático vem ativado. Ao atualizar da versão 2.4.27 ou anterior, ele é reativado uma vez, mesmo que você já o tenha desligado. Desative em **Configurações → Geral** se preferir. As consultas manuais continuam disponíveis.

Para consultar as estatísticas públicas diariamente pelo Vortex, o serviço recebe apenas o servidor e o ID da conta de cada jogador das duas equipes. Nomes, divisão por equipe, ID da batalha, chat e replays não são enviados. O histórico fica disponível por cerca de 31 dias após a última consulta ou inclusão e é apagado quando o perfil privado é confirmado. A primeira consulta depende do histórico já registrado. O cache, o histórico e os logs resumidos ficam nos dados locais de aplicativos do Windows. O banco do PotatoAlert é aberto apenas para leitura.

[↑ Índice](#guide)

<a name="updates"></a>

## Atualizações

**Configurações → Atualizações e ajuda → Verificar atualizações**

[![Atualizações](screenshots/pt-br/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/pt-br/updates.png)

A verificação ocorre ao iniciar e a cada hora. Cada versão gera um aviso por sessão. Se a instalação automática estiver ativa em **Atualizações e ajuda**, a contagem de 60 segundos pausa quando você volta ao jogo. O download pode ser retomado. O tamanho e o SHA-256 são verificados antes de instalar e reiniciar.

[↑ Índice](#guide) · [Compilação e testes](#build)

<a name="build"></a>

## Compilação e testes

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

O Rust processa os replays em fluxo contínuo. O C# cuida da pontuação, do histórico, da interface e da leitura alternativa. A biblioteca nativa já vem no pacote. Para usar a API pública da WG, defina `WATER_QUALITY_WG_APP_ID`. Caso contrário, o aplicativo usa o Vortex.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Ajuste o caminho do jogo e o número de relatórios esperados (649 no exemplo). Os comandos medem o desempenho após o aquecimento, comparam C# e Rust sem o cache de relatórios e conferem os relatórios salvos sem alterá-los.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

[↑ Índice](#guide)
