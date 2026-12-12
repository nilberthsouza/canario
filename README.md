# Canário

Controle do fone **QCY H3** no Windows 11: cancelamento de ruído, transparência,
equalizador de 7 bandas, bateria e bloqueio do modo chamada. Fica na bandeja e não
pede administrador.

<p>
  <img src="docs/controles.png" width="49%" alt="Controle de ruído e perfis de cancelamento">
  <img src="docs/equalizador.png" width="49%" alt="Equalizador, bloqueio do modo chamada e inicialização">
</p>

## Compilar e instalar

    .\build.ps1
    .\install.ps1

Instala em `%LOCALAPPDATA%\Programs\Canario`. Configuração e log em `%APPDATA%\Canario`.

## Como funciona

- Comandos pela porta serial Bluetooth (SPP) criada no pareamento, no protocolo RCSP da JieLi
  com as extensões da QCY. Referências: Soonkeira/QCYH3-HeadphonesController,
  zhang-jh-1/qcy-h3-controller-zh e jvdutrag/h3p (GitHub).
- Modo chamada: o microfone do fone é desativado no Windows. Desligar a opção no app reativa.

## Remover

Desligue "Bloquear modo chamada" (reativa o microfone), desligue "Iniciar com o Windows",
saia pelo ícone da bandeja e apague a pasta de instalação.
