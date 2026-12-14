# MTDesk

Programinha pra controlar um PC Windows a partir de outro. É um `.exe` só, não pede cadastro e não passa por servidor nenhum.

Aviso logo de cara: isso aqui foi feito em vibecoding. Quem escreveu o código foi uma IA, eu fui pedindo o que queria. Ninguém fez auditoria de segurança, então use por sua conta e risco, de preferência só entre PCs seus.

## Como usar

Baixe o `MTDesk.exe` em [Releases](../../releases) e deixe nos dois PCs, numa pasta fixa onde dê pra gravar (tipo `C:\MTDesk`). O Windows pode reclamar na primeira vez porque o executável não tem certificado de assinatura de código.

No PC que vai ser controlado, escolha a rede (Radmin VPN, Tailscale ou um IP seu em outra rede), vá em "Permitir acesso", crie uma senha de pelo menos 8 caracteres e clique no botão. Libere no firewall quando ele perguntar.

No outro, em "Conectar", clique em "Adicionar", coloque o IP e a senha e dê dois cliques no PC. A lista mostra quem está online, quem está ligado sem acesso liberado e quem está offline.

Dá pra marcar pra ele abrir junto com o Windows já aceitando conexão. Ele também procura versão nova no GitHub e se atualiza.

## O que ainda não faz

- Não controla a tela de bloqueio nem o aviso de administrador (UAC).
- Em janela aberta como administrador, mouse e teclado só funcionam se o MTDesk do outro lado também estiver como administrador.
- Só mostra o monitor principal e não tem áudio.
- A imagem vai em JPEG, então pra jogar não serve.

## Sobre segurança

A conexão usa TLS. A senha não é enviada: cada lado prova pro outro que sabe qual é, e essa prova fica presa ao certificado daquela conexão. Depois de cinco erros o IP fica bloqueado por 5 minutos.

O PC controlado só aceita quem vem da rede escolhida (`26.0.0.0/8` no Radmin, `100.64.0.0/10` no Tailscale, ou a mesma sub-rede do IP informado) e ele mesmo. Enquanto tiver alguém conectado aparece um aviso na tela com botão pra desconectar. Senhas salvas ficam cifradas com a DPAPI do Windows, e uma atualização só é instalada se a assinatura bater com a chave pública que vem dentro do programa.

Mesmo assim:

- Use senha longa. Alguém que se meta no meio da conexão não consegue entrar, mas consegue guardar a tentativa e ficar tentando adivinhar a senha depois.
- Não abra a porta no roteador pra internet. Foi feito pra VPN ou rede local.
- Quem tem a senha mexe no PC como se estivesse sentado na frente dele.

## Compilando

Precisa do [.NET SDK](https://dotnet.microsoft.com/download) 8 ou mais novo.

```powershell
dotnet publish MTDesk.csproj -c Release -o publish
```

## Publicando versões

Se fizer um fork, gere sua própria chave e troque `UpdateRepository` e `UpdatePublicKey` no `MTDesk.csproj`:

```powershell
dotnet run --project tools/Signer -- keygen
```

A chave privada fica em `%USERPROFILE%\.mtdesk\release-key.pem`. Guarde uma cópia, porque sem ela quem já tem o programa instalado não aceita mais atualização.

Pra lançar uma versão, aumente o `Version` no `MTDesk.csproj` e rode:

```powershell
.\release.ps1
```
