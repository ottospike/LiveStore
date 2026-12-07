# LiveStore

App de bandeja para Windows que deixa sua conta da Twitch assistindo, em segundo plano, lives de parceiros do **RubinOT** (Tibia). Serve para acumular Live Coins e pontos de canal sem deixar uma aba aberta.

- **Um arquivo só** (`LiveStore.exe`, ~80 KB). Não tem instalador e não pede admin.
- **Modo leve (padrão):** não abre navegador nenhum. Fica no chat da live com a sua conta e pede o vídeo como o player faz, a cada 20 s, sem baixar o vídeo. Usa ~35 MB de memória e poucos MB de internet por dia. Testado: as Live Coins contam igual.
- **Modo navegador (opcional):** usa o **Chrome ou Edge que você já tem**, invisível, mudo e em 160p (~480 MB). É o único que também resgata o bônus de pontos do canal.
- Escolhe sozinho uma live de Tibia/RubinOT com mais viewers e troca quando ela acaba.
- Ícone roxo na bandeja, com uma bolinha de status: verde = assistindo, amarela = aguardando, vermelha = sem login ou erro, cinza = pausado.
- Painel mínimo: o canal atual, a **estimativa de Live Coins da sessão** e a lista de quem está ao vivo (duplo clique fixa um canal). O resto (pausar, modo, iniciar com o Windows, configuração, registro e print da aba no modo navegador) fica no menu do ícone da bandeja.
- Visual com a paleta do RubinOT. Se você colocar uma imagem em `%LOCALAPPDATA%\LiveStore\logo.png`, ela aparece no painel e no ícone da janela, só no seu PC.
- Notificações do Windows quando a conta desconecta, quando a internet cai e quando há atualização.
- Opção de iniciar com o Windows.
- Só roda uma cópia do app e só assiste uma live por vez.

## Privacidade

- Fala **apenas com a Twitch** (`gql.twitch.tv`, `twitch.tv`, o chat `irc-ws.chat.twitch.tv` e o vídeo `usher.ttvnw.net`). A exceção é a busca por atualização, explicada abaixo, que consulta o GitHub.
- Não tem telemetria, servidor local nem "boost" de outros canais.
- Seu login fica num perfil de navegador separado, em `%LOCALAPPDATA%\LiveStore\perfil`, e não sai do seu PC.

## Como usar

1. Baixe o `LiveStore.exe` em [Releases](../../releases) e coloque numa pasta fixa (não na pasta Downloads).
   - O Windows SmartScreen pode avisar porque o arquivo não é assinado. Clique em **Mais informações → Executar assim mesmo**.
2. Clique em **Entrar na Twitch** e faça login na janela que abrir. Ela fecha sozinha quando o login der certo. Se você já estiver logado, o app percebe e nem abre a janela.
3. Pronto. Ele fica perto do relógio. Clique no ícone para abrir o painel.

Fechar ou minimizar o painel só esconde o app na bandeja. Para encerrar de verdade, use **Sair** no menu do ícone.

Requisitos: Windows 10/11 e Chrome ou Edge.

### Para as Live Coins contarem (regras do RubinOT)

Segundo a [wiki da Live Store](https://wiki.rubinot.com/en/live-store):

- sua conta do RubinOT precisa estar **vinculada à sua conta da Twitch** (uma vez só, em Manage Account ou na janela da Live Store);
- **seu personagem precisa estar online no jogo** enquanto a live é assistida. O LiveStore não faz isso por você;
- a live precisa ter **`!rubinot` no título**. O LiveStore só escolhe lives assim;
- assistir várias lives ao mesmo tempo não multiplica. O ganho é de 10 Live Coins a cada 5 minutos.

## Atualização

- Ao abrir e a cada 6 h, o app consulta `api.github.com` para ver se existe versão nova. Se existir, aparece o botão roxo **Atualizar p/ vX** no painel e uma notificação.
- Ao clicar, ele baixa o novo `LiveStore.exe` deste repositório, confere a **assinatura digital** do autor e reinicia sozinho em poucos segundos. O login continua salvo.
- Ele nunca atualiza sem você clicar.
- Se a assinatura não conferir, a atualização é recusada. Assim, nem alguém que invadisse este repositório conseguiria distribuir um `.exe` falso.
- O menu da bandeja também tem **Verificar atualização**, para checar na hora.

## Configuração

Os arquivos ficam em `%LOCALAPPDATA%\LiveStore\config.json`. O botão **Config** no painel abre esse arquivo.

| Campo | O que faz |
|---|---|
| `team` | Twitch Team usada para descobrir parceiros (padrão `rubinot`) |
| `canais` | Canais extras que também valem |
| `favoritos` | Canais com prioridade quando estão ao vivo, na ordem da lista. Também dá para favoritar com o botão direito na lista do painel (aparecem com ★) |
| `prioridadeViewers` | Lives com pelo menos este número de viewers passam na frente de tudo, até dos favoritos (padrão `4000`; `0` desliga) |
| `ignorar` | Canais que nunca serão assistidos |
| `soTibia` | Só assiste lives em Tibia ou com "Rubin" no título (padrão `true`) |
| `exigirRubinot` | Só assiste lives com `!rubinot` no título, a regra do RubinOT para contar Live Coins (padrão `true`) |
| `checarSeg` | Intervalo entre checagens, em segundos (de 20 a 3600) |
| `modoLeve` | `true` (padrão) = sem navegador; `false` = navegador invisível com resgate de bônus. Também dá para trocar no painel e no menu da bandeja |
| `navegador` | Caminho manual do `chrome.exe`, `msedge.exe` ou `brave.exe`, se não for achado sozinho |

Os arquivos `livestore.log` e `perfil/` ficam na mesma pasta.

**Para desinstalar:** desmarque "Iniciar com o Windows", feche pelo **Sair** e apague o `.exe` e a pasta `%LOCALAPPDATA%\LiveStore`.

## De onde vem a lista de quem está ao vivo

O app consulta a API pública da Twitch (`gql.twitch.tv`) sem usar a sua conta:

1. os membros da Twitch Team `rubinot`;
2. os canais listados em `canais` no `config.json`.

Ele fica com quem está **ao vivo** com `!rubinot` no título e escolhe nesta ordem: **1)** live com 4.000+ viewers (`prioridadeViewers`); **2)** seus favoritos, na ordem; **3)** a live com mais viewers. Canal fixado (duplo clique) vem antes de tudo. Para não perder os blocos de 5 min que o RubinOT credita por canal, ele só troca para uma live maior quando ela tem pelo menos 15% mais viewers e ele já está há 10 min na atual. Ele também troca sozinho quando:

- a live acaba;
- o streamer sai de Tibia;
- uma raid leva a aba para outro canal.

## Resiliência

- **Internet caiu:** tenta de novo a cada 20 s e recarrega a live assim que a conexão volta.
- **Vídeo travou:** depois de 2 checagens sem o vídeo avançar, recarrega a live.
- **Navegador fechou ou travou:** encerra o navegador travado e abre outro sozinho. Se o app fechar, o navegador invisível fecha junto.
- **Memória:** a aba é recarregada a cada 4 h e o navegador invisível reinicia a cada 24 h, porque o player da Twitch cresce em abas abertas por muitas horas.
- **Sessão da Twitch expirou:** o ícone fica vermelho e aparece uma notificação. Clicar nela abre o login.

## Compilar você mesmo

Não precisa instalar nada: o compilador C# já vem no Windows (.NET Framework 4.x).

```bat
build.bat
```

O resultado é o `LiveStore.exe`, gerado ao lado do `LiveStore.cs`. Todo o código está em um único arquivo para facilitar a auditoria.

Uma versão compilada por você não tem a assinatura do autor. Ela funciona normalmente, mas a atualização pelo botão vai instalar a versão oficial assinada.

## Avisos

- **Não use em PC compartilhado** com outras contas do Windows (lan house, acesso remoto). O navegador invisível é controlado por uma porta local (só `127.0.0.1`). Outro usuário logado na mesma máquina poderia, em tese, ler a sessão da Twitch por ela.
- Visualização automatizada pode ir contra os Termos da Twitch, e **a conta pode ser punida**. Use por sua conta e risco.
- Projeto pessoal e não oficial, sem vínculo com a Twitch ou com o RubinOT.
