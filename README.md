# LiveStore

App de bandeja para Windows que deixa sua conta da Twitch assistindo, em segundo plano, lives de parceiros do **RubinOT** (Tibia). Serve para acumular Live Coins e pontos de canal sem deixar uma aba aberta.

- **Um arquivo só** (`LiveStore.exe`, ~60 KB). Não tem instalador e não pede admin.
- Usa o **Chrome ou Edge que você já tem**, invisível (headless), mudo e em 160p.
- Escolhe sozinho uma live de Tibia/RubinOT com mais viewers e troca quando ela acaba.
- Resgata o bônus de pontos do canal.
- Ícone na bandeja com o status (verde = assistindo, amarelo = aguardando, vermelho = sem login).
- Painel com a lista de quem está ao vivo, um canal fixo opcional e "Print da aba" para ver o que o navegador invisível está exibindo.
- Opção de iniciar com o Windows.

## Privacidade

- Fala **apenas com a Twitch** (`gql.twitch.tv` e `twitch.tv`).
- Não tem telemetria, atualização automática, servidor local nem "boost" de outros canais.
- Seu login fica num perfil de navegador separado, em `%LOCALAPPDATA%\LiveStore\perfil`, e não sai do seu PC.

## Como usar

1. Baixe o `LiveStore.exe` em [Releases](../../releases) e abra.
   - O Windows SmartScreen pode avisar porque o arquivo não é assinado. Clique em **Mais informações → Executar assim mesmo**.
2. Clique em **Entrar na Twitch** e faça login na janela que abrir. Ela fecha sozinha quando o login der certo.
3. Pronto. Ele fica perto do relógio. Clique duas vezes no ícone para abrir o painel.

Requisitos: Windows 10/11 e Chrome ou Edge.

## Configuração

Os arquivos ficam em `%LOCALAPPDATA%\LiveStore\config.json`. O botão **Config** no painel abre esse arquivo.

| Campo | O que faz |
|---|---|
| `team` | Twitch Team usada para descobrir parceiros (padrão `rubinot`) |
| `canais` | Canais extras que também valem |
| `favoritos` | Canais que têm prioridade quando estão ao vivo, na ordem da lista |
| `ignorar` | Canais que nunca serão assistidos |
| `soTibia` | Só assiste lives em Tibia ou com "Rubin" no título (padrão `true`) |
| `checarSeg` | Intervalo entre checagens, em segundos (mínimo 20) |
| `navegador` | Caminho manual do `chrome.exe` ou `msedge.exe`, se não for achado sozinho |

Os arquivos `livestore.log` e `perfil/` ficam na mesma pasta. Para desinstalar, desmarque "Iniciar com o Windows", feche o app e apague o `.exe` e essa pasta.

## Compilar você mesmo

Não precisa instalar nada: o compilador C# já vem no Windows (.NET Framework 4.x).

```bat
build.bat
```

O resultado é o `LiveStore.exe`, gerado ao lado do `LiveStore.cs`. Todo o código está em um único arquivo para facilitar a auditoria.

## Aviso

Projeto pessoal e não oficial, sem vínculo com a Twitch ou com o RubinOT. Automatizar a visualização pode ir contra os termos de uso. Use por sua conta.
