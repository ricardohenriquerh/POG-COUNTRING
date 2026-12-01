# POG-COUNTRING

Contador de tentativas de chefes do **Elden Ring** para Windows. Ele lê o nome na barra de vida e procura as mensagens de vitória e derrota na tela. O overlay mostra o chefe, a tentativa e o resultado enquanto o jogo está em primeiro plano.

## Jogar com o contador

1. Baixe o `POG-COUNTRING.zip` na página de [releases](https://github.com/ricardohenriquerh/POG-COUNTRING/releases) e extraia o executável.
2. Abra o `POG-COUNTRING.exe` e deixe o Elden Ring no modo **janela sem bordas**.
3. Volte ao jogo. O contador começa a registrar quando detecta a barra de vida de um chefe.

Use **Overlay ativo** para mostrar ou ocultar o overlay. O botão **Abrir CSV** aparece quando o histórico é criado.

O arquivo `Tentativas-Elden-Ring.csv` fica na mesma pasta do executável. Para atualizar, feche o programa e substitua somente o executável nessa pasta. Se mover o programa, leve o CSV junto.

## Como a contagem funciona

- Quando o texto na tela é reconhecido, o histórico registra **Vitória** ou **Derrota**. Se o combate terminar sem uma confirmação visual, o resultado pode ficar **Inconclusiva**.
- **Menor vida** mostra a menor porcentagem estimada na barra de vida do chefe durante a tentativa. Uma vitória confirmada aparece como **0%**. Registros antigos e tentativas sem leituras confiáveis ficam sem porcentagem.
- Após uma vitória registrada, o próximo chefe com o mesmo nome abre um novo encontro, começando na tentativa 1. Dois chefes com nomes idênticos encontrados antes de uma vitória podem compartilhar a contagem, pois ela se baseia na tela.
- O reconhecimento de texto roda localmente pelo OCR do Windows. O programa precisa de pelo menos um idioma de OCR instalado e reconhece mensagens de fim de combate em português e inglês.

## Gerar o build

Em um Windows de 64 bits com .NET Framework 4.8, execute no PowerShell:

```powershell
.\build.ps1 -Test
```

O script compila o aplicativo, testa o reconhecimento com cenas simuladas e gera `dist/POG-COUNTRING.exe` e `dist/POG-COUNTRING.zip`. O ZIP contém apenas o executável.

O código C# está em `src/`. O ícone editável e os recursos incorporados ao executável estão em `assets/`.
