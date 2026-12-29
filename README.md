# Otimizador

Programa para Windows que libera o PC para jogos, mostra o que pesa no sistema e ajuda a limpar e ajustar o Windows. É um único `.exe`, sem instalação.

## Baixar

Baixe o [`Otimizador.exe`](Otimizador.exe) e abra. Funciona no Windows 10 (1809 ou mais novo) e no Windows 11.

O arquivo não tem assinatura digital, então o Windows pode mostrar um aviso do SmartScreen. Se preferir, [compile você mesmo](#compilar).

## O que ele faz

**Início**
- **Visão geral:** as peças do PC e o que dá para melhorar.
- **Jogo e turbo:** fecha programas, para serviços dispensáveis e libera memória. No modo jogo, abre o jogo com prioridade, na resolução escolhida e em tela cheia (se o jogo permitir). O que foi fechado é fechado de novo se tentar voltar, menos o jogo e o que você marcar. Ao encerrar, a resolução, os serviços e a energia voltam ao que eram.
- **Ícone perto do relógio:** ligue o turbo ou o modo jogo e limpe caches e temporários pelo botão direito, mesmo com o jogo já aberto. O X da janela só a esconde; para fechar, use "Sair".

**Programas**
- **Aplicativos abertos:** memória e CPU de cada um, para fechar o que não usa.
- **Iniciar com o Windows:** liga e desliga o que abre junto.
- **O que abre sozinho:** programas, tarefas e serviços que não são do Windows, com aviso para os suspeitos.
- **Desinstalar apps:** remove apps da Loja e abre o desinstalador dos programas comuns.

**Windows**
- **Recursos do Windows** e **Políticas:** ajustes que podem ser desfeitos.
- **Limpeza:** temporários, caches e logs.
- **Zona de risco:** ajustes que podem afetar a segurança. Leia o risco antes de aplicar.

**Acompanhar**
- **Monitoramento:** FPS, tempo de quadro, uso, temperatura, frequência, consumo e memória, também por cima do jogo. Só aparece na lista o que a placa de vídeo (AMD, NVIDIA ou Intel) informa.
- **Restauração:** ver, criar, excluir e usar os pontos de restauração do Windows.

## Antes de usar

> **Aviso:** este programa altera configurações do Windows e é fornecido "como está", sem garantia. Use por sua conta e risco. O autor não se responsabiliza por perda de dados, falhas ou outros danos decorrentes do uso.

- **Salve seu trabalho.** O modo turbo fecha programas, e o modo jogo fecha à força.
- O modo jogo para a área de trabalho. Para sair, use Alt+Tab até o Otimizador e clique em "Encerrar Modo Turbo". Se a tela não voltar, reinicie o PC.
- Em computador da empresa, peça autorização à TI.
- Crie um ponto de restauração antes de mudar políticas ou a Zona de risco.
- O programa roda como usuário comum e pede administrador só quando precisa.

A temperatura da CPU usa o [PawnIO](https://pawnio.eu), um driver de código aberto. Ele só é baixado se você pedir e pode ser removido na própria aba Monitoramento.

As preferências ficam em `%AppData%\Otimizador`.

## Compilar

Não precisa instalar nada: o compilador já vem com o Windows. No PowerShell, na pasta do projeto:

```powershell
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /optimize+ /codepage:65001 /target:winexe /win32icon:Otimizador.ico /r:System.IO.Compression.dll /out:Otimizador.exe Otimizador.cs Extras.cs Turbo.cs Jogo.cs Prioridade.cs Geral.cs Monitor.cs Temperatura.cs Vigia.cs Tela.cs
```

O comando dos testes está no início do [`Teste.cs`](Teste.cs).

## Licença

[MIT com Commons Clause](LICENSE): pode usar, modificar e distribuir de graça, mantendo o aviso de autoria. **Não pode vender** o programa nem serviços baseados nele. Sem garantia.
