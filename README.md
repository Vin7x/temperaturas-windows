# Temperaturas para Windows

Painel portátil para consultar as temperaturas do processador, da placa de vídeo, da memória RAM e da placa-mãe. O ícone fica na área de notificação do Windows, perto do relógio. Compatível com Windows 10 e 11 com .NET Framework 4.7.2 ou posterior.

## Como usar

1. Baixe o executável na [página de versões](https://github.com/Vin7x/temperaturas-windows/releases) e salve-o na pasta em que pretende mantê-lo.
2. Abra o executável e clique no termômetro na bandeja. Se estiver oculto, abra a seta **˄** perto do relógio.
3. Clique em **Ativar leituras**. O painel baixa a versão 0.9.6 do Libre Hardware Monitor e verifica o SHA-256 do ZIP oficial. Você também pode baixar o ZIP no GitHub e usar **Opções → Fonte das leituras → Importar ZIP oficial**.
4. Em **Opções → Mostrar dispositivos**, marque os componentes que deseja acompanhar.

O painel inicia oculto e salva a seleção de dispositivos. A primeira execução configura o início automático quando você entrar na sua conta do Windows. Use **Iniciar com o Windows**, no menu do ícone, para alterar essa configuração. Para encerrar o programa, use **Sair**.

## Sensores e dependências

A disponibilidade dos sensores depende do hardware. Se um componente aparecer como **Sensor indisponível**, você pode consultar a [edição oficial assinada do PawnIO](https://pawnio.eu/) e usar **Reabrir como administrador** para as leituras que precisarem de permissões elevadas. A instalação do driver é separada.

O painel usa a biblioteca do [Libre Hardware Monitor 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6), distribuída sob a [MPL 2.0 e os avisos do projeto](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6#license).

## Como compilar

Abra o PowerShell na pasta do repositório e execute:

```powershell
.\build.ps1
```

O script usa o compilador do .NET Framework disponível no Windows e gera `dist/Temperaturas.exe`.
