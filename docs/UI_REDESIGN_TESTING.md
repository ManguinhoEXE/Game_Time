# Testing Guide - GameLauncher UI Redesign

## Pasos para Ejecutar la Aplicación

### Requisitos
- .NET 8 SDK instalado
- Visual Studio 2022, VS Code, o línea de comandos
- Gamepad compatible (GameSir Nova Lite, Xbox controller, etc.)

### Ejecutar desde terminal
```bash
cd GameLauncher
dotnet run --project src\GameLauncher.UI.Wpf
```

### Ejecutar desde Visual Studio
1. Abre `GameLauncher.sln`
2. Establece `GameLauncher.UI.Wpf` como proyecto de inicio
3. Presiona `F5` o `Ctrl+F5`

---

## Testing en HomePage (Biblioteca de Juegos)

### Visual
- [ ] Título "Biblioteca de Juegos" es prominente en 48pt
- [ ] SearchBox tiene border cian y es de fácil lectura
- [ ] Game cards tienen imágenes, títulos y botón JUGAR
- [ ] Instrucciones de control son visibles en la parte inferior
- [ ] Botones "Vista" y "Actualizar" están al pie

### Navegación con Teclado
- [ ] ⬅️ ➡️ desplaza horizontalmente por juegos
- [ ] ⬆️ ⬇️ cambia de fila (si hay múltiples filas)
- [ ] `Enter` o `Space` lanza el juego seleccionado
- [ ] `F` pone el foco en el SearchBox
- [ ] SearchBox filtra títulos correctamente

### Navegación con Gamepad
- [ ] Left Stick ⬅️ ➡️ desplaza por juegos
- [ ] Left Stick ⬆️ ⬇️ cambia fila
- [ ] 🅰️ lanza el juego
- [ ] 🅱️ vuelve al menú anterior
- [ ] Menu button (START) muestra controles o menú

### Interacción
- [ ] Botón "JUGAR" en cada card es clickeable
- [ ] Las cards responden a hover (cambio visual)
- [ ] La búsqueda funciona mientras se escribe
- [ ] El botón "Actualizar" recarga la lista

---

## Testing en AdminPage (Administrador de Procesos)

### Visual
- [ ] Título "Administrador de Procesos" es prominente
- [ ] SearchBox tiene border cian
- [ ] Tarjetas de estadísticas (Procesos, RAM, Estado) son visibles
- [ ] Lista de procesos tiene scroll
- [ ] Botones de acción están al pie (4 botones en fila)
- [ ] Instrucciones de control son visibles

### Navegación con Teclado
- [ ] ⬆️ ⬇️ navega por la lista de procesos
- [ ] `Enter` selecciona proceso y abre menú de acciones
- [ ] SearchBox filtra por nombre de proceso
- [ ] Tab se mueve entre controles

### Navegación con Gamepad
- [ ] Left Stick ⬆️ ⬇️ navega por procesos
- [ ] 🅰️ finaliza el proceso seleccionado (con confirmación)
- [ ] 🅱️ finaliza árbol de proceso
- [ ] ❌ cambia prioridad
- [ ] 🅱️ vuelve a la página anterior

### Interacción
- [ ] El botón "Actualizar" recarga la lista de procesos
- [ ] Los procesos seleccionados se resaltan (fondo cian)
- [ ] La búsqueda filtra en tiempo real
- [ ] Los botones de acción son funcionales

---

## Testing de Consistencia Visual

### Paleta de Colores
- [ ] Fondo general: oscuro profundo (#1a1a2e)
- [ ] Elementos principales: azul oscuro (#16213E)
- [ ] Accento principal: cian (#00D9FF)
- [ ] Texto: blanco
- [ ] Consistencia entre HomePage y AdminPage

### Tipografía
- [ ] Títulos: 48pt Bold, prominentes
- [ ] Subtítulos: 12-16pt, claros
- [ ] Botones: Bold, legibles
- [ ] Instrucciones: 14pt, secundarias

### Espaciado
- [ ] Márgenes generosos alrededor de elementos
- [ ] Padding consistente en botones
- [ ] Separación clara entre secciones
- [ ] No hay aglomeración de UI

---

## Troubleshooting

### Problema: La app no compila
```bash
# Limpia y reconstruye
dotnet clean src\GameLauncher.UI.Wpf
dotnet build src\GameLauncher.UI.Wpf
```

### Problema: El gamepad no funciona
1. Verifica que el gamepad esté conectado
2. Revisa la consola de salida para logs de gamepad
3. En AdminPage, prueba la navegación con teclado primero
4. Reinicia la app

### Problema: Las imágenes de juegos no se muestran
1. Verifica que los juegos fueron descobertos correctamente (Steam, Epic, Ubisoft)
2. Los thumbnails deben estar en la BD
3. Usa el botón "Actualizar" para recargar

### Problema: Botones no responden
1. Asegúrate que la página tiene el foco (haz click en ella)
2. Prueba con Enter/Space en lugar de gamepad
3. Reinicia la app

---

## Casos de Prueba Automáticos

Para ejecutar tests (si existen):
```bash
dotnet test
```

---

## Checklist Final

Antes de declarar el rediseño como completado:
- [ ] Compilación exitosa sin errores
- [ ] App ejecuta sin crashes
- [ ] HomePage carga y muestra juegos
- [ ] AdminPage carga y muestra procesos
- [ ] Navegación con teclado funciona
- [ ] Navegación con gamepad funciona (o está lista para pruebas)
- [ ] UI es visualmente consistente
- [ ] Espaciado y tipografía son correctos
- [ ] README fue actualizado
- [ ] Documentación técnica fue creada

---

## Notas para el Desarrollador

- Los estilos de botón están centralizados en `Page.Resources` con `CyberButtonStyle`
- Las transiciones de focus se manejan automáticamente por WPF
- Los colores están hardcodeados pero pueden extraerse a resources si se necesita tema switchable
- Las instrucciones de control son placeholders; pueden personalizarse según los controles reales

