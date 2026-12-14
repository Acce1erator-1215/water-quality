# Water Quality para World of Warships

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · **Português (Brasil)** · [Español](README.es.md)

Compare as equipes, reveja o placar de uma batalha e confira o desempenho recente de um jogador. O aplicativo lê os replays do jogo sem precisar de outro programa.

⬇　**[Baixar para Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[Guia ilustrado](manual/pt-br.md)**

![Equipes](manual/images/pt-br-teams.png)

[Instalação e idioma](manual/pt-br.md#install)　 · 　[Avalie os adversários no início da batalha](manual/pt-br.md#teams)　 · 　[Encontrar uma batalha](manual/pt-br.md#history)　 · 　[Entender o placar](manual/pt-br.md#report)　 · 　[Consultar um jogador](manual/pt-br.md#stats)

---

## Primeiros passos

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> O arquivo já inclui o .NET. Clique com o botão direito e selecione Extrair Tudo.

1. Extraia todo o conteúdo do arquivo ZIP e execute `水質檢測器.exe`.
2. Em **Configurações → Geral**, escolha a pasta que contém `WorldOfWarships.exe`, o servidor e o idioma da interface. Dá para definir o idioma dos nomes dos navios separadamente.
3. No **Histórico**, selecione uma batalha para ver as duas equipes ou exportar um CSV. Quando só há uma lista de jogadores, a consulta é feita em segundo plano. Acompanhe o progresso na parte de baixo da janela. Ao reabrir o aplicativo, a consulta continua de onde parou.

**Carma**　O número ao lado do apelido é o carma, que reflete elogios e denúncias. Um traço indica ausência de dados. No histórico, o carma atual aparece em turquesa.

**Configurações → Geral**　Iniciar o Water Quality junto com o World of Warships

Detecta o jogo em segundo plano após você entrar no Windows, mesmo quando esta janela está fechada.

---

## Como ler as estatísticas

Em **Estatísticas**, alterne entre **Recentes** e **Geral**. BXP significa XP base. Se aparecer 35/43 ao lado do PR, o cálculo levou em conta 35 das 43 batalhas. Um traço indica que não há dados confirmados. Uma nova consulta mostra os dados públicos do momento da consulta.

## Histórico compartilhado e dados locais

O registro automático vem ativado. Ao atualizar da versão 2.4.27 ou anterior, ele é reativado uma vez, mesmo que você já o tenha desligado. Desative em **Configurações → Geral** se preferir. As consultas manuais continuam disponíveis.

Para consultar as estatísticas públicas diariamente pelo Vortex, o serviço recebe apenas o servidor e o ID da conta de cada jogador das duas equipes. Nomes, divisão por equipe, ID da batalha, chat e replays não são enviados. O histórico fica disponível por cerca de 31 dias após a última consulta ou inclusão e é apagado quando o perfil privado é confirmado. A primeira consulta depende do histórico já registrado. O cache, o histórico e os logs resumidos ficam nos dados locais de aplicativos do Windows. O banco do PotatoAlert é aberto apenas para leitura.

## Atualizações

A verificação ocorre ao iniciar e a cada hora. Cada versão gera um aviso por sessão. Se a instalação automática estiver ativa em **Atualizações e ajuda**, a contagem de 60 segundos pausa quando você volta ao jogo. O download pode ser retomado. O tamanho e o SHA-256 são verificados antes de instalar e reiniciar.

<details>
<summary><strong>Compilação e testes</strong></summary>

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

</details>
