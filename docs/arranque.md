# Arranque del entorno

Desde la raíz del repo, en cada sesión nueva del Codespace.

## Terminal 1: el panel de trazas (dejarla abierta)

    # Solo si `aspire` no existe (Codespace nuevo o tras un Rebuild):
    curl -sSL https://aspire.dev/install.sh | bash   # después, abrir una terminal nueva

    aspire dashboard run --allow-anonymous

Panel en el puerto 18888 (pestaña Ports). No hacer el puerto público.

## Terminal 2: modelo y ejecución

    source scripts/ollama.sh qwen2.5:3b      # con "source", no sin él
    ollama run qwen2.5:3b "di hola"          # calentar el modelo
    dotnet run --project src/Week01 -- data/sample/gastos_test.csv 100 V1Definiciones

Argumentos: [archivo de gastos] [máximo de gastos] [versión de prompt]

Para depurar (desactivado por defecto):

    TRACE_CONSOLE=1 TRACE_CONTENT=1 dotnet run --project src/Week01 -- ...

- `TRACE_CONSOLE=1`: imprime las trazas en la consola.
- `TRACE_CONTENT=1`: guarda el prompt y la respuesta completos en las trazas.

## Comprobaciones si algo falla

- `echo $MODEL` vacío → falta el `source`.
- Error 500 de Ollama → `free -h`: el modelo no cabe en memoria (el 7B necesita la máquina de 4 núcleos).
- `which dotnet` debe apuntar a `.local/share/dotnetup`.