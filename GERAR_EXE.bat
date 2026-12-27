@echo off
setlocal
title Video Audio Enhancer 1.1 - Publicacao
cd /d "%~dp0"
where dotnet >nul 2>&1
if errorlevel 1 (
  echo Instale um SDK do .NET compativel com o alvo .NET 8 e tente novamente.
  pause
  exit /b 1
)
dotnet publish "VideoAudioEnhancer.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "Publicacao"
if errorlevel 1 (
  echo ERRO NA PUBLICACAO. Veja as mensagens acima.
  pause
  exit /b 1
)
if exist "ffmpeg\ffmpeg.exe" if exist "ffmpeg\ffprobe.exe" (
  if not exist "Publicacao\ffmpeg" mkdir "Publicacao\ffmpeg"
  xcopy /E /I /Y "ffmpeg\*" "Publicacao\ffmpeg\"
  if errorlevel 1 (
    echo Falha ao copiar FFmpeg. Copie os arquivos manualmente.
    pause
    exit /b 1
  )
)
echo.
echo Executavel gerado em: %CD%\Publicacao\VideoAudioEnhancer.exe
echo Se o FFmpeg nao estiver junto, localize a pasta bin dentro do aplicativo.
pause
