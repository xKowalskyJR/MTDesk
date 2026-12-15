using System.ComponentModel;

namespace MTDesk;

// O programa é escrito em português; o inglês é procurado aqui pelo próprio texto.
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    private bool _english;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool English
    {
        get => _english;
        set
        {
            if (_english == value) return;
            _english = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(English)));
        }
    }

    public static string T(string text) => Current.English && Translations.TryGetValue(text, out var other) ? other : text;

    public static string F(string text, params object?[] values) => string.Format(T(text), values);

    internal static readonly Dictionary<string, string> Translations = new()
    {
        // Janela principal
        ["Atualizações"] = "Updates",
        ["Verificando atualizações..."] = "Checking for updates...",
        ["Computadores"] = "Computers",
        ["Este computador"] = "This computer",
        ["Configurações"] = "Settings",
        ["Atividade"] = "Activity",
        ["Adicionar computador"] = "Add computer",
        ["Editar computador"] = "Edit computer",
        ["Nenhum computador cadastrado"] = "No computers yet",
        ["Use o botão Adicionar computador para começar."] = "Use the Add computer button to get started.",
        ["Clique na imagem de um computador para conectar."] = "Click a computer's picture to connect.",
        ["Conectar área de trabalho"] = "Connect to desktop",
        ["Transferir arquivos"] = "Transfer files",
        ["Online"] = "Online",
        ["Offline"] = "Offline",
        ["Verificando..."] = "Checking...",
        ["Editar"] = "Edit",
        ["Remover"] = "Remove",
        ["Remover computador?"] = "Remove computer?",
        ["\"{0}\" será removido da lista."] = "\"{0}\" will be removed from the list.",
        ["Não foi possível salvar a lista: {0}"] = "Could not save the list: {0}",
        ["Não foi possível ler a senha salva. Edite o computador e informe a senha novamente."] =
            "The saved password could not be read. Edit the computer and type it again.",
        ["Conectando em {0}..."] = "Connecting to {0}...",
        ["Dados para acessar este computador de outro lugar."] = "What you need to reach this computer from somewhere else.",
        ["Trocar rede"] = "Change network",
        ["Copiar IP"] = "Copy IP",
        ["Senha (mínimo {0} caracteres)"] = "Password (at least {0} characters)",
        ["Permitir acesso"] = "Allow access",
        ["Conectando..."] = "Connecting...",
        ["Procurar atualizações"] = "Check for updates",
        ["Procurando atualização..."] = "Looking for updates...",
        ["Atualizando para a versão {0}..."] = "Updating to version {0}...",
        ["Atualizando... {0:F0} de {1:F0} MB"] = "Updating... {0:F0} of {1:F0} MB",
        ["Atualizando... {0:F0} MB"] = "Updating... {0:F0} MB",
        ["Porta"] = "Port",
        ["Porta inválida"] = "Invalid port",
        ["Use um número de 1 a 65535."] = "Use a number from 1 to 65535.",
        ["Use um número de 1 a 65535 na porta."] = "Use a number from 1 to 65535 for the port.",
        ["Porta de acesso"] = "Access port",
        ["Vale na próxima vez que o acesso for permitido. Quem conecta precisa usar a mesma."] = "Applies the next time access is allowed. Whoever connects must use the same one.",
        ["Escolher"] = "Choose",
        ["Padrão"] = "Default",
        ["Pasta dos arquivos recebidos"] = "Folder for received files",
        ["Área de trabalho"] = "Desktop",
        ["na área de trabalho deste computador"] = "on this computer's desktop",
        ["em {0}"] = "in {0}",
        ["{0} do computador remoto. Salvar {1}?"] = "{0} from the remote computer. Save {1}?",
        ["Captura"] = "Screenshot",
        ["Salva uma imagem da tela remota na pasta Imagens."] = "Saves an image of the remote screen in the Pictures folder.",
        ["Captura salva em {0}"] = "Screenshot saved to {0}",
        ["Não foi possível salvar a captura: {0}"] = "Could not save the screenshot: {0}",
        ["Gerar senha forte e copiar"] = "Generate strong password and copy",
        ["Senha nova copiada"] = "New password copied",
        ["Desativar acesso"] = "Stop access",
        ["Aguardando conexão"] = "Waiting for a connection",
        ["Acesso desligado"] = "Access off",
        ["Detectando a rede..."] = "Detecting the network...",
        ["Nenhuma rede escolhida"] = "No network selected",
        ["{0}: rede não encontrada"] = "{0}: network not found",
        ["Endereço deste computador na rede {0}"] = "This computer's address on {0}",

        // Configurações
        ["Aparência"] = "Appearance",
        ["Tema"] = "Theme",
        ["Escuro"] = "Dark",
        ["Claro"] = "Light",
        ["Idioma"] = "Language",
        ["Iniciar com o Windows e permitir acesso"] = "Start with Windows and allow access",
        ["Ao ligar o computador, ele já aceita conexões."] = "The computer accepts connections as soon as it starts.",
        ["Controlar programas de administrador"] = "Control administrator programs",
        ["Necessário para controlar o Gerenciador de Tarefas e outros programas elevados."] =
            "Needed to control Task Manager and other elevated programs.",
        ["Tela preta durante o acesso"] = "Black screen during access",
        ["Quem estiver diante deste computador não vê o que é feito remotamente."] =
            "Anyone in front of this computer cannot see what is done remotely.",
        ["Programa"] = "Program",
        ["Ao fechar, manter na bandeja"] = "Keep in the tray when closed",
        ["O X da janela só esconde o programa."] = "The window's X only hides the program.",
        ["Sair do MTDesk"] = "Quit MTDesk",
        ["Antes, defina em Este computador uma senha com pelo menos {0} caracteres."] =
            "First set a password of at least {0} characters under This computer.",
        ["Não foi possível salvar a configuração: {0}"] = "Could not save the settings: {0}",
        ["Controlar programas de administrador?"] = "Control administrator programs?",
        ["O MTDesk será instalado em Arquivos de Programas e passará a ser executado como administrador. Quem souber a senha terá controle de administrador deste computador."] =
            "MTDesk will be installed in Program Files and will run as administrator. Anyone who knows the password gets administrator control of this computer.",
        ["Ativar"] = "Turn on",
        ["Cancelar"] = "Cancel",
        ["Desligar o modo administrador?"] = "Turn off administrator mode?",
        ["O controle remoto deixará de funcionar em programas elevados, como o Gerenciador de Tarefas."] =
            "Remote control will stop working on elevated programs such as Task Manager.",
        ["Desligar"] = "Turn off",
        ["Modo administrador desligado"] = "Administrator mode is off",
        ["Abra o MTDesk novamente em:\n{0}"] = "Open MTDesk again from:\n{0}",
        ["Ative o modo administrador"] = "Turn on administrator mode",
        ["Para usar a tela preta, ligue antes \"Controlar programas de administrador\"."] =
            "To use the black screen, first turn on \"Control administrator programs\".",
        ["Ativar a tela preta?"] = "Turn on the black screen?",
        ["Enquanto houver alguém conectado, a tela deste computador fica preta. Para isso é instalado aqui um certificado, criado neste computador e removido quando a opção é desativada."] =
            "While someone is connected, this computer's screen stays black. This installs a certificate created on this computer, removed when you turn the option off.",
        ["Não foi possível remover a tela preta: {0}"] = "Could not remove the black screen: {0}",
        ["Não foi possível ativar a tela preta: {0}"] = "Could not turn on the black screen: {0}",
        ["Não foi possível alterar a inicialização do Windows: {0}"] = "Could not change Windows startup: {0}",
        ["Defina uma senha com pelo menos {0} caracteres."] = "Set a password with at least {0} characters.",
        ["Não foi possível permitir o acesso: {0}"] = "Could not allow access: {0}",
        ["Sem atualização automática"] = "No automatic updates",
        ["Esta compilação não tem um repositório configurado."] = "This build has no repository configured.",
        ["Nenhuma atualização disponível"] = "No updates available",
        ["Você está usando a versão mais recente ({0})."] = "You are on the latest version ({0}).",
        ["Não foi possível verificar atualizações"] = "Could not check for updates",
        ["Não foi possível verificar atualizações: {0}"] = "Could not check for updates: {0}",
        ["Atenção"] = "Attention",

        // Bandeja
        ["MTDesk continua aberto"] = "MTDesk is still running",
        ["Clique no ícone da bandeja para voltar."] = "Click the tray icon to come back.",
        ["MTDesk: acesso remoto ativo ({0})"] = "MTDesk: remote access active ({0})",
        ["Desconectar acesso remoto"] = "Disconnect remote access",
        ["Abrir o MTDesk"] = "Open MTDesk",
        ["Sair"] = "Quit",

        // Janelas menores
        ["Nome"] = "Name",
        ["Endereço IP"] = "IP address",
        ["Senha"] = "Password",
        ["Salvar"] = "Save",
        ["Campos obrigatórios"] = "Required fields",
        ["Informe o endereço IP e a senha."] = "Enter the IP address and the password.",
        ["Rede"] = "Network",
        ["Selecione a rede pela qual este computador receberá conexões."] = "Choose the network this computer will accept connections from.",
        ["Outra rede (informar o endereço IP)"] = "Another network (type the IP address)",
        ["Continuar"] = "Continue",
        ["Endereços deste computador:"] = "This computer's addresses:",
        ["não encontrado"] = "not found",
        ["IP próprio"] = "Own IP",
        ["IP inválido"] = "Invalid IP",
        ["Informe um endereço IPv4 deste computador."] = "Enter an IPv4 address of this computer.",
        ["Atualização"] = "Update",
        ["Nova versão disponível"] = "New version available",
        ["Depois"] = "Later",
        ["Atualizar agora"] = "Update now",
        ["Versão {0} disponível. Versão instalada: {1}."] = "Version {0} is available. Installed: {1}.",
        ["Atualizando..."] = "Updating...",
        ["Baixando {0:F0} MB"] = "Downloading {0:F0} MB",
        ["Baixando {0:F0} de {1:F0} MB"] = "Downloading {0:F0} of {1:F0} MB",
        ["Verificando a assinatura e instalando..."] = "Checking the signature and installing...",
        ["Não foi possível atualizar"] = "Could not update",
        ["Tentar novamente"] = "Try again",
        ["Fechar"] = "Close",
        ["Minimizar"] = "Minimize",
        ["Maximizar"] = "Maximize",
        ["Restaurar"] = "Restore",

        // Tela remota
        ["Desconectar"] = "Disconnect",
        ["Tela"] = "Screen",
        ["Ajustar imagem"] = "Picture",
        ["Opções"] = "Options",
        ["Tela preta"] = "Black screen",
        ["Enviar arquivo"] = "Send file",
        ["Qualidade da imagem"] = "Image quality",
        ["Resolução"] = "Resolution",
        ["Quadros por segundo (máximo)"] = "Frames per second (maximum)",
        ["Tamanho na janela"] = "Size in the window",
        ["Exibir o cursor remoto"] = "Show the remote cursor",
        ["Ouvir o áudio remoto"] = "Play remote audio",
        ["Área de transferência compartilhada"] = "Shared clipboard",
        ["Tela cheia"] = "Full screen",
        ["Sair da tela cheia"] = "Leave full screen",
        ["Aguardando a tela..."] = "Waiting for the screen...",
        ["Cancelar o envio"] = "Cancel transfer",
        ["Baixa"] = "Low",
        ["Média"] = "Medium",
        ["Alta"] = "High",
        ["Original"] = "Original",
        ["Ajustar"] = "Fit",
        ["Esticar"] = "Stretch",
        ["Tela {0} ({1}), principal"] = "Screen {0} ({1}), main",
        ["Tela {0} ({1})"] = "Screen {0} ({1})",
        ["Atualize o MTDesk no computador remoto para usar este recurso."] = "Update MTDesk on the remote computer to use this.",
        ["Envia para a área de trabalho do outro computador. Também dá para arrastar."] =
            "Sends to the other computer's desktop. You can also drag files in.",
        ["Liga ou desliga a tela preta no computador remoto."] = "Turns the black screen on the remote computer on or off.",
        ["Para usar a tela preta, ative o modo administrador no computador remoto."] =
            "To use the black screen, turn on administrator mode on the remote computer.",
        ["A tela do computador remoto fica preta enquanto houver alguém conectado. Para isso é instalado nele um certificado, criado lá mesmo e removido quando a opção é desativada."] =
            "The remote computer's screen stays black while someone is connected. This installs a certificate created there, removed when you turn the option off.",
        ["Tela preta ativa no computador remoto"] = "Black screen active on the remote computer",
        ["A tela preta falhou: a tela remota está visível"] = "The black screen failed: the remote screen is visible",
        ["Tela preta desligada"] = "Black screen off",
        ["Tela preta inativa"] = "Black screen inactive",
        ["A tela do computador remoto está visível para quem estiver diante dele."] =
            "The remote computer's screen is visible to anyone in front of it.",
        ["Conexão encerrada"] = "Connection closed",

        // Arquivos
        ["Enviar para o computador remoto"] = "Send to the remote computer",
        ["Atualização necessária"] = "Update required",
        ["Atualize o MTDesk no computador remoto para enviar arquivos."] = "Update MTDesk on the remote computer to send files.",
        ["Preparando o envio..."] = "Preparing...",
        ["Enviando 1 arquivo"] = "Sending 1 file",
        ["Enviando {0} arquivos"] = "Sending {0} files",
        ["{0} de {1}"] = "{0} of {1}",
        ["Envio concluído"] = "Transfer complete",
        ["Envio com falhas"] = "Transfer had errors",
        ["1 arquivo salvo na área de trabalho remota"] = "1 file saved to the remote desktop",
        ["{0} arquivos salvos na área de trabalho remota"] = "{0} files saved to the remote desktop",
        ["Alguns arquivos não foram enviados"] = "Some files were not sent",
        ["Envio cancelado"] = "Transfer cancelled",
        ["Envio interrompido"] = "Transfer interrupted",
        ["\"{0}\" e outros ({1} arquivos, {2})"] = "\"{0}\" and others ({1} files, {2})",
        ["Receber arquivo?"] = "Receive file?",
        ["{0} do computador remoto. Salvar na área de trabalho deste computador?"] =
            "{0} from the remote computer. Save it to this computer's desktop?",
        ["Receber"] = "Receive",
        ["Recusar"] = "Decline",
        ["Recebendo..."] = "Receiving...",
        ["Arquivo recebido"] = "File received",
        ["Recebimento com falhas"] = "Receiving had errors",
        ["Recebimento cancelado"] = "Receiving cancelled",
        ["1 arquivo salvo na área de trabalho"] = "1 file saved to the desktop",
        ["{0} arquivos salvos na área de trabalho"] = "{0} files saved to the desktop",
        ["Pedido inválido."] = "Invalid request.",
        ["Nome de arquivo inválido."] = "Invalid file name.",
        ["A pasta de destino aponta para fora da área de trabalho."] = "The destination folder points outside the desktop.",
        ["O arquivo chegou maior do que o anunciado."] = "The file arrived larger than announced.",
        ["nenhum arquivo em andamento."] = "no file in progress.",
        ["O arquivo chegou incompleto."] = "The file arrived incomplete.",
        ["{0}: o computador remoto não confirmou o recebimento."] = "{0}: the remote computer did not confirm it.",

        // Conexão, registro e erros
        ["O computador remoto não respondeu. Verifique o endereço IP, a rede, o firewall e se o acesso está permitido nele."] =
            "The remote computer did not answer. Check the IP address, the network, the firewall and whether access is allowed there.",
        ["O computador remoto encerrou a conexão. Verifique se ambos estão na mesma rede e na mesma versão do MTDesk."] =
            "The remote computer closed the connection. Check that both are on the same network and MTDesk version.",
        ["O computador remoto não está executando uma versão compatível do MTDesk."] =
            "The remote computer is not running a compatible MTDesk version.",
        ["Resposta inesperada do computador remoto."] = "Unexpected answer from the remote computer.",
        ["Não foi possível validar a identidade do computador remoto."] = "Could not verify the remote computer's identity.",
        ["Senha incorreta."] = "Wrong password.",
        ["Muitas tentativas incorretas. Aguarde 5 minutos."] = "Too many wrong attempts. Wait 5 minutes.",
        ["Já existe uma conexão ativa nesse computador."] = "That computer already has an active connection.",
        ["Conexão recusada."] = "Connection refused.",
        ["A conexão foi perdida ou encerrada pelo computador remoto."] = "The connection was lost or closed by the remote computer.",
        ["Conexão recusada de {0} (fora da rede escolhida)."] = "Connection refused from {0} (outside the chosen network).",
        ["{0} conectou."] = "{0} connected.",
        ["{0} desconectou."] = "{0} disconnected.",
        ["{0} está bloqueado."] = "{0} is blocked.",
        ["Senha incorreta recebida de {0}."] = "Wrong password received from {0}.",
        ["Envio de arquivo interrompido: {0}"] = "File transfer interrupted: {0}",
        ["Arquivo recebido: {0}"] = "File received: {0}",
        ["Falha ao receber arquivo. {0}"] = "Failed to receive a file. {0}",
        ["Não foi possível transmitir o áudio: {0}"] = "Could not stream audio: {0}",
        ["Captura de tela: {0}."] = "Screen capture: {0}.",
        ["Tela indisponível: computador bloqueado ou aguardando confirmação de administrador."] =
            "Screen unavailable: the computer is locked or waiting for an administrator confirmation.",
        ["Erro ao enviar a tela: {0}"] = "Error sending the screen: {0}",
        ["Não foi possível mostrar a tela preta."] = "Could not show the black screen.",
        ["A tela preta foi fechada."] = "The black screen was closed.",
        ["O modo administrador está desligado."] = "Administrator mode is off.",
        ["Tela preta ligada remotamente."] = "Black screen turned on remotely.",
        ["Tela preta desligada remotamente."] = "Black screen turned off remotely.",
        ["Não foi possível mudar a tela preta: {0}"] = "Could not change the black screen: {0}",
        ["O Windows não criou a tarefa de inicialização."] = "Windows did not create the startup task.",
        ["A assinatura da atualização é inválida. Nada foi instalado."] = "The update's signature is invalid. Nothing was installed.",
        ["A versão do arquivo baixado difere da anunciada. Nada foi instalado."] =
            "The downloaded file's version does not match. Nothing was installed.",
        ["Arquivo de atualização grande demais."] = "The update file is too large.",
        ["Não foi possível ativar o modo administrador"] = "Could not turn on administrator mode",
        ["Erro inesperado"] = "Unexpected error",
        ["O Windows não assinou a janela de privacidade. "] = "Windows did not sign the privacy window. ",
    };
}
