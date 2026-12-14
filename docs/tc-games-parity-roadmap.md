# Plano de evolução — XtMapper Desktop (referência funcional: TC Games)

Este documento define a próxima etapa do cliente Windows sem substituir o motor Android existente.

## Direção do produto

O XtMapper deve evoluir de uma janela de espelhamento com encaminhamento de input para uma central de jogo Android no Windows: conectar, espelhar, escolher um perfil, editar controles visualmente, salvar por jogo e iniciar a sessão. A referência é a experiência de uso do TC Games; não copiar marca, interface ou implementação proprietária.

Princípio técnico obrigatório: **scrcpy transmite; XtMapper controla**. O scrcpy permanece display-only (com --no-control). Todo input de gameplay passa pelo daemon XtMapper e pelos handlers Android existentes.

## O que já existe (base implementada)

- Cliente WPF .NET 8 e pacote Windows x64.
- Detecção ADB por USB e espelhamento scrcpy incorporado.
- Bridge Android autenticada por token de sessão.
- Encaminhamento de teclado, mouse relativo, botões e scroll.
- Encaminhamento para KeyEventHandler / MouseEventHandler.
- Liberação de teclas e botões ao perder foco/desconectar.
- Builds Android debug e Windows x64 aprovados no GitHub Actions.

Esses itens foram compilados; ainda precisam de validação em aparelho real e jogo.

## Experiência alvo

### 1. Tela inicial / dispositivos
- Estado claro: desconectado, aguardando autorização, conectado, serviço XtMapper ausente, sessão pronta.
- Cartão do dispositivo com modelo, serial abreviado, resolução, orientação e conexão USB/Wi-Fi.
- Ações primárias: conectar, iniciar espelhamento, iniciar controle, encerrar sessão.
- Diagnóstico guiado para depuração USB, autorização ADB e serviço de mapeamento.

### 2. Área de jogo
- Espelhamento integrado com proporção preservada e opção de ajustar/encaixar.
- Modo janela e tela cheia.
- Barra discreta com FPS/resolução/bitrate e estado de input.
- Opções de qualidade configuráveis, sem reiniciar o canal de controle.
- Reconexão e restauração da sessão após desconexões transitórias.

### 3. Editor visual de controles (maior prioridade funcional)
- Alternar entre Jogar e Editar controles.
- Overlay transparente sobre a imagem do Android.
- Arrastar, posicionar, redimensionar e remover pontos de controle.
- Tipos iniciais: tecla/ação de toque, D-pad/joystick, botão de ação, mira Mouse Aim e área de câmera.
- Mostrar a tecla atribuída sobre cada elemento.
- Assistente de atribuição: selecionar elemento, pressionar tecla desejada, confirmar.
- Grade, alinhamento, zoom e desfazer/refazer.
- Salvar, duplicar, renomear e excluir layouts por jogo.
- Importar/exportar perfil em formato versionado e documentado.

Regra: não criar um segundo motor de input no Windows. O editor deve produzir uma representação de perfil que o Android consiga carregar e executar usando os handlers existentes. Antes de gravar perfis, mapear o formato real atual de configuração no Android e criar uma camada de compatibilidade/migração. Não inventar campos ou gravar JSON paralelo que o daemon ignore.

### 4. Perfis e jogos
- Biblioteca de jogos reconhecidos/associados manualmente.
- Perfil padrão por jogo e perfis alternativos.
- Presets iniciais apenas quando forem mapeamentos reais e testados; não publicar layouts fictícios.
- Vincular o jogo ao pacote Android quando possível.
- Troca de perfil com confirmação e feedback.

### 5. Conectividade e estabilidade
- USB como caminho principal inicial.
- ADB Wi-Fi com pareamento Android 11+ como etapa posterior.
- Reconectar bridge e vídeo independentemente.
- Heartbeat/protocolo versionado, timeout e liberação de input garantida.
- Testes para foco, rotação, DPI, desconexão de cabo, suspensão e encerramento abrupto.

### 6. Qualidade de vida
- Tela cheia, proporção, rotação e escala.
- Opções de FPS, resolução máxima e bitrate.
- Áudio opcional.
- Atalhos configuráveis para mostrar/ocultar controles, sair da tela cheia e liberar input.
- Logs exportáveis com dados sensíveis/token removidos.

## Ordem de implementação

1. Auditoria do modelo de perfis Android: localizar classes, persistência, serialização, coordenadas e lifecycle dos handlers. Não alterar formatos até conhecer compatibilidade.
2. Contrato de perfil compartilhado: documentar schema versionado e validar leitura/escrita no Android com testes.
3. Editor visual mínimo: overlay, seleção, arraste, escala e um tipo de botão; persistir usando o contrato real.
4. D-pad e Mouse Aim: suportar zonas/gestos com geometria correta e testar no aparelho.
5. Biblioteca de perfis/jogos: CRUD, duplicação, associação por pacote e import/export.
6. Polimento da sessão: fullscreen, qualidade, reconexão, áudio e Wi-Fi.
7. Validação real: Android físico, Free Fire e pelo menos um jogo com controles diferentes.

## Critérios de aceite para se aproximar de TC Games

- Usuário consegue conectar o telefone e jogar sem depender de editar o perfil no telefone.
- Usuário consegue criar e mover controles diretamente sobre o espelhamento.
- Layout fica salvo por jogo e continua correto após reconectar/reabrir.
- D-pad, mira, botões e gestos chegam aos handlers originais sem input preso.
- Alterar resolução/orientação/DPI não desloca os pontos.
- Existe indicação visível quando vídeo está conectado mas o motor XtMapper não está pronto.

## Limites atuais — não apresentar como concluído

O editor visual, gerenciamento de perfis pelo Windows, associação automática de jogos, Wi-Fi, áudio e opções avançadas de sessão ainda não estão implementados. A bridge e o espelhamento ainda não foram validados fisicamente em Free Fire. A próxima entrega de código deve começar pela auditoria dos perfis Android, pois o editor só será confiável se editar o formato que o motor atual realmente consome.
