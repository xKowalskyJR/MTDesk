# MTDesk

Controle remoto entre PCs Windows, em um único `.exe`, sem cadastro e sem servidor.

> Este projeto foi desenvolvido em **vibecoding**: o código foi escrito por IA a partir das instruções de quem mantém o repositório. Não passou por auditoria de segurança independente. Use por sua conta e risco, de preferência entre os seus próprios computadores.

## O que faz

- Mostra a tela principal do outro PC e envia mouse e teclado.
- Lista de PCs salvos, com indicação de online, ligado sem acesso ou offline.
- Escolha da rede: Radmin VPN, Tailscale ou um IP seu em outra rede.
- Opção de iniciar com o Windows já aceitando conexões.
- Atualização automática pelas releases do GitHub, com assinatura verificada.

## Como usar

1. Baixe o `MTDesk.exe` em [Releases](../../releases) e coloque numa pasta fixa em que você possa gravar, como `C:\MTDesk`. Faça isso nos dois PCs.
2. No PC que será controlado: escolha a rede, vá em **Permitir acesso**, crie uma senha de pelo menos 8 caracteres e clique no botão. Permita o programa no firewall.
3. No outro PC: em **Conectar**, clique em **Adicionar**, informe o IP e a senha, e dê dois cliques no item.

O executável não tem certificado de assinatura de código, então o Windows pode exibir o aviso do SmartScreen na primeira execução.

## Segurança

- O tráfego vai dentro de TLS. A senha não é enviada: os dois lados provam que a conhecem, e a prova é ligada ao certificado da conexão.
- Só há conexões da rede escolhida: `26.0.0.0/8` (Radmin), `100.64.0.0/10` (Tailscale) ou a mesma sub-rede do IP informado. Conexões da própria máquina são aceitas.
- Cinco senhas erradas bloqueiam o IP por 5 minutos.
- Enquanto alguém está conectado aparece um aviso com o botão **Desconectar**.
- As senhas salvas são cifradas com a DPAPI do Windows.
- Uma atualização só é instalada se a assinatura ECDSA conferir com a chave pública embutida no programa.

Limites que vale conhecer:

- Use uma senha longa. Quem conseguir se colocar no meio da conexão não entra no PC, mas pode guardar a tentativa e tentar adivinhar a senha depois.
- Não exponha a porta na internet com redirecionamento no roteador. O programa foi feito para VPN ou rede local.
- Quem tem a senha controla o PC como se estivesse sentado na frente dele.

## Limitações

- Não controla a tela de bloqueio nem o aviso do UAC.
- Janelas de administrador só aceitam entrada se o MTDesk controlado rodar como administrador.
- Só o monitor principal, sem áudio.
- A imagem vai em JPEG; não serve para jogos.

## Compilar

Precisa do [.NET SDK](https://dotnet.microsoft.com/download) 8 ou mais novo.

```powershell
dotnet publish MTDesk.csproj -c Release -o publish
```

## Publicar uma versão

Se você fizer um fork, gere a sua própria chave e troque `UpdateRepository` e `UpdatePublicKey` no `MTDesk.csproj`:

```powershell
dotnet run --project tools/Signer -- keygen
```

A chave privada fica em `%USERPROFILE%\.mtdesk\release-key.pem`. Guarde uma cópia: sem ela os programas já instalados não aceitam novas versões.

Para cada versão nova, aumente `Version` no `MTDesk.csproj` e rode:

```powershell
.\release.ps1
```
