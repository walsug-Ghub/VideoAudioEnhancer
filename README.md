# Video Audio Enhancer 1.1

Aplicativo para Windows desenvolvido em C# Windows Forms, destinado à amplificação, compressão e normalização do áudio de vídeos sem recodificar a imagem.

## Principais recursos

- Amplificação manual e automática de áudio.
- Compressor personalizado com predefinição inspirada no Audacity.
- Normalização de pico.
- Limitador para controle de picos de áudio.
- Conversão opcional de áudio 5.1 para estéreo.
- Preservação dos canais originais, quando desejado.
- Comparação do volume integrado em LUFS.
- Prévia do áudio original e modificado.
- Processamento em lote de vários vídeos.
- Preservação da imagem sem recodificação.
- Preservação de legendas incorporadas compatíveis.
- Saída MKV com áudio FLAC ou AAC.
- Memorização das configurações.
- Preservação dos arquivos originais.
- Interface em português brasileiro.

## Configuração recomendada do compressor

| Parâmetro | Valor |
|---|---:|
| Threshold | -20 dB |
| Ganho make-up | 4 dB |
| Knee | 5 dB |
| Ratio | 10:1 |
| Lookahead | 1 ms |
| Attack | 10 ms |
| Release | 150 ms |
| Teto de pico | -1 dBFS |
| Normalização após compressor | Ativada |

Esses parâmetros foram validados em testes práticos de reprodução de vídeos. Os resultados podem variar conforme as características do áudio original.

## Requisitos

- Windows 10 ou Windows 11 de 64 bits.
- FFmpeg e FFprobe.
- SDK .NET compatível com o alvo .NET 8, para compilação.
- Visual Studio, opcional para desenvolvimento.

## Instalação e compilação

1. Baixe ou clone este repositório.
2. Extraia os arquivos para uma pasta de sua preferência.
3. Baixe o FFmpeg em https://ffmpeg.org/download.html.
4. Copie ffmpeg.exe e ffprobe.exe para a subpasta ffmpeg.
5. Execute o arquivo GERAR_EXE.bat.
6. Abra Publicacao/VideoAudioEnhancer.exe.

## Como utilizar

1. Adicione um ou mais arquivos de vídeo.
2. Selecione o tratamento de áudio desejado.
3. Configure os parâmetros do compressor.
4. Compare as prévias original e modificada.
5. Clique em Processar vídeos.
6. Abra a pasta de saída para acessar os vídeos processados.

Os arquivos originais não são sobrescritos.

## Tecnologias utilizadas

- C#
- Windows Forms
- .NET 8
- FFmpeg
- FFprobe
- FLAC
- AAC
- EBU R128 / LUFS

## Validação

A versão 1.1 foi compilada e testada no Windows, incluindo reprodução final, sincronismo, legendas, qualidade de imagem e processamento em lote.

O compressor utiliza filtros do FFmpeg e não reproduz exatamente o algoritmo interno do Audacity.

## Documentação

Consulte o arquivo LEIA-ME.txt para obter instruções detalhadas.

A pasta Testes contém scripts e resultados dos testes dos filtros FFmpeg.

## Dependências externas

O FFmpeg é um projeto independente, sujeito às suas próprias licenças.

Site oficial: https://ffmpeg.org/

Os executáveis do FFmpeg não estão incluídos neste repositório.

## Autor

Waldir Issao Suguimoto

Projeto desenvolvido em colaboração com o ChatGPT.

## Versão atual

1.1.0 — Dezembro de 2026
