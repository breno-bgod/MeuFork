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

O gerenciamento básico de perfis pelo Windows agora está implementado por uma bridge autenticada: listar, abrir e salvar perfis existentes, com recarga do motor Android. O editor ainda é textual; posicionamento visual por arrastar/soltar, associação automática de jogos, Wi-Fi, áudio e opções avançadas de sessão seguem pendentes. A bridge e o espelhamento ainda não foram validados fisicamente em Free Fire. A próxima entrega de código deve começar pela auditoria dos perfis Android, pois o editor só será confiável se editar o formato que o motor atual realmente consome.


## Auditoria do formato real de perfis Android (14/12/2026)

A auditoria do código confirmou que o XtMapper **já possui um formato de perfil textual próprio**; não devemos criar um JSON paralelo para gameplay.

- Persistência: `KeymapProfiles`, usando SharedPreferences `profiles`.
- Um perfil é armazenado como um `StringSet` de linhas.
- `saveProfile(...)` normaliza `APPLICATION`, `SCREENSIZE` e `ENABLED`.
- `parse(...)` reconstrói os elementos a partir dessas linhas.
- `KeymapProfile.scale(width, height)` adapta coordenadas quando a resolução muda.
- O carregamento de runtime passa por `IRemoteServiceCallback.requestKeymapProfile()`; `InputService.reloadKeymap()` recria os handlers após obter o perfil atualizado.

### Linhas de perfil identificadas

| Elemento | Representação atual |
|---|---|
| Botão/tecla | `KEY_<nome> x y offset` |
| D-pad | `DPAD ...` ou `DPAD_UDLR ...` com geometria e quatro códigos |
| Swipe | `SWIPE_KEY ...` com duas teclas e dois pontos |
| Shift | `SHIFT_KEY ...` (validado por `ShiftKey.isValidData`) |
| Mouse Aim | `MOUSE_AIM ...` com centro, limites, dimensões e sensibilidade |
| Clique direito | `MOUSE_RIGHT x y` |
| Câmera | `CAMERA ...` |
| Mouse Walk | `MOUSE_WALK ...` |
| Metadados | `APPLICATION`, `SCREENSIZE`, `ENABLED` |

### Consequência para o editor Windows

O editor deve manipular coordenadas na resolução-base do perfil e preservar todas as linhas que não entende. A primeira versão do editor precisa suportar, no mínimo, botões de toque e D-pad; Mouse Aim exige um editor de região/centro e sensibilidade, não apenas um ponto clicável.

Antes de habilitar gravação remota, a integração Android precisa resolver sem ambiguidades qual perfil está ativo, validar o pacote associado, preservar macros e elementos desconhecidos, gravar atomicamente e solicitar reload do perfil ativo. O cliente Windows não deve sobrescrever um perfil com base em uma cópia antiga: será necessário comparar uma revisão/hash antes de salvar.

## Correção de estabilidade nesta etapa

- `DpadHandler.cancelPendingEvents()` agora invalida callbacks pendentes e envia UP no último ponto quando o joystick virtual já estava ativo. Isso evita deixar o joystick do jogo pressionado ao cancelar/reiniciar o handler.
- Esta alteração foi aplicada no Android; ainda precisa passar pelo build Android e por teste físico.


## Atualização de implementação — editor inicial de perfis Windows

- A bridge autenticada agora aceita `PROFILE_LIST`, `PROFILE_GET` e `PROFILE_SAVE`.
- O cliente Windows lista perfis reais do SharedPreferences Android, abre suas linhas originais e salva no formato nativo consumido pelo XtMapper.
- A gravação mantém as regras textuais não reconhecidas desde que permaneçam no editor e solicita `InputService.reloadKeymap()`.
- Limites de tamanho e validação de nome/pacote foram adicionados ao protocolo.
- A leitura devolve uma revisão SHA-256; o salvamento é recusado se o perfil tiver sido alterado desde que foi aberto (proteção contra sobrescrita concorrente).
- O editor entregue nesta etapa é textual, não é ainda o editor visual do TC Games. Não há posicionamento por mouse, overlay de controles, preview de coordenadas nem proteção contra edição concorrente por hash/revisão.
- O build dos commits desta etapa e a validação em aparelho real ainda precisam ser confirmados.
