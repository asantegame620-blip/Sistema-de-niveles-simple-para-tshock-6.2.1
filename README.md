# SistemaNivelesRPG (TShock 6.2.1)

Plugin de sistema de niveles (1 al 250) para servidores de **Terraria 1.4.5.8** con **TShock 6.2.1**.

## Características
- **Niveles:** Del 1 al 250.
- **Escalado:** Cada nivel requiere un **40% más de XP** que el anterior.
- **Recompensas por nivel:** **+5 de Vida máxima** y **+4 de Maná máximo** por cada nivel subido.
- **XP dinámica:** Gana experiencia proporcional a la vida máxima del monstruo derrotado con texto flotante sobre el personaje.

## Instalación
1. Descarga `SistemaNiveles.dll` desde la pestaña **Actions** (o compílalo con `dotnet build -c Release`).
2. Colócalo en la carpeta `ServerPlugins/` de tu servidor TShock.
3. Ejecuta `/group addperm default niveles.usar` en la consola del servidor.
