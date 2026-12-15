# MTDesk

Controle um PC Windows a partir de outro. É um `.exe` só, não pede cadastro e não passa por servidor nenhum.

Aviso logo de cara: isso aqui foi feito em vibecoding. Quem escreveu o código foi uma IA, eu fui pedindo o que queria. Ninguém fez auditoria de segurança, então use por sua conta e risco, de preferência só entre PCs seus.

## Como usar

Baixe o `MTDesk.exe` em [Releases](../../releases) e deixe nos dois PCs, numa pasta fixa onde dê pra gravar (tipo `C:\MTDesk`). O Windows pode reclamar na primeira vez porque o executável não tem certificado de assinatura de código.

No computador que vai ser controlado, escolha a rede (Radmin VPN, Tailscale ou um IP seu em outra rede), vá em "Este computador", crie uma senha de pelo menos 8 caracteres e clique em "Permitir acesso". Libere no firewall quando ele perguntar.

No outro, em "Computadores", clique em "Adicionar computador", coloque o IP e a senha e clique na imagem do cartão. Se o outro PC usa uma porta diferente da padrão (45820), informe no cadastro; a porta daquele PC se troca em "Configurações". Cada cartão mostra se o PC está online e a última tela vista nele (guardada cifrada no seu PC).

Em cima da tela remota fica a barra: qual monitor ver, ajustes de imagem (qualidade, resolução, quadros por segundo e tamanho na janela), opções (cursor, som, área de transferência, tela cheia), tela preta, captura de tela (salva em Imagens\MTDesk), envio de arquivo e o menu Diagnóstico, que mostra latência, variação, quadros por segundo, taxa de dados e outros números da conexão, com a opção de deixar um resumo sobre a tela. A transmissão pode ser clássica (JPEG, funciona em qualquer PC) ou Modo Jogo (vídeo H.264 pelo codificador do Windows, com a placa de vídeo quando existe); no Auto, o Modo Jogo é usado sempre que o outro computador oferece. O menu principal se esconde enquanto o acesso está aberto.

Texto e imagem copiados em um PC podem ser colados no outro. Para mandar arquivos ou pastas, arraste para cima da tela remota: eles caem na área de trabalho do computador controlado, sem sobrescrever nada. No sentido contrário, arraste um arquivo na tela remota e solte fora da imagem (na barra de cima ou fora da janela): o programa pergunta se você quer receber. Os dois PCs precisam estar na versão 1.3.0 ou mais nova. Em "Configurações" dá para escolher a pasta onde os arquivos recebidos são salvos.

Fechar a janela no X deixa o MTDesk na bandeja, ainda funcionando. Em "Configurações" dá para desligar isso, sair, trocar entre tema escuro e claro e entre português e inglês.

Dá pra marcar pra ele abrir junto com o Windows já aceitando conexão. Ele também procura versão nova no GitHub e se atualiza.

## O que ainda não faz

- Não controla a tela de bloqueio nem a janela de confirmação do administrador (UAC).
- Em programas abertos como administrador (o Gerenciador de Tarefas é um), mouse e teclado só funcionam se o PC controlado estiver com "Controlar programas de administrador" marcado.
- Mostra um monitor por vez.
- Em internet lenta a imagem perde qualidade enquanto se mexe e volta a ficar nítida quando para.
- A imagem vai em JPEG, então pra jogar não serve.

## Modo administrador

Marcando "Controlar programas de administrador", o Windows pede confirmação uma vez, o MTDesk é copiado para `Arquivos de Programas` e passa a abrir elevado, sem perguntar de novo. As configurações vão para uma pasta onde só administrador grava. Lembre que, assim, quem tiver a senha tem controle de administrador do PC.

## Tela preta

Com o modo administrador ligado, dá para marcar "Tela preta durante o acesso": enquanto alguém estiver conectado, os monitores do computador controlado ficam pretos, e quem controla continua vendo tudo. Ela some quando a conexão termina ou fica muda por 20 segundos.

Também dá para ligar e desligar pela barra da tela remota, desde que o modo administrador já esteja ativo no outro PC.

Para cobrir também o menu Iniciar, o MTDesk cria um certificado naquele computador, marca como confiável, assina a janela preta e apaga a chave. Desmarcar a opção remove o certificado. Em computador de empresa, confira antes se isso é permitido.

A tela de bloqueio, a de Ctrl+Alt+Del e a confirmação de administrador aparecem por cima, e o ponteiro do mouse continua visível.

## Sobre segurança

A conexão usa TLS. A senha não é enviada: cada lado prova pro outro que sabe qual é, e essa prova fica presa ao certificado daquela conexão. Depois de cinco erros o IP fica bloqueado por 5 minutos.

O PC controlado só aceita quem vem da rede escolhida (`26.0.0.0/8` no Radmin, `100.64.0.0/10` no Tailscale, ou a mesma sub-rede do IP informado) e ele mesmo. Enquanto tiver alguém conectado, o ícone na bandeja ganha um ponto vermelho, e o menu dele tem a opção de desconectar. Senhas salvas ficam cifradas com a DPAPI do Windows, e uma atualização só é instalada se a assinatura bater com a chave pública que vem dentro do programa.

Mesmo assim:

- Use senha longa. Alguém que se meta no meio da conexão não consegue entrar, mas consegue guardar a tentativa e ficar tentando adivinhar a senha depois.
- Não abra a porta no roteador pra internet. Foi feito pra VPN ou rede local.
- Quem tem a senha mexe no PC como se estivesse sentado na frente dele, e pode ouvir o que estiver tocando.
- Com a área de transferência compartilhada, o que você copiar durante o acesso vai para o outro PC, e vice-versa. Dá para desligar em "Opções".

## Compilando

Precisa do [.NET SDK](https://dotnet.microsoft.com/download) 8 ou mais novo.

```powershell
dotnet publish MTDesk.csproj -c Release -o publish
```
