# Testing Guide - Rediseño HomePage Cyberpunk + Navegación Gamepad Restaurada

## 🎮 Objetivo
Verificar que la navegación con gamepad funciona correctamente en la nueva interfaz de HomePage estilo Cyberpunk 2077, con cards focusables, panel de info y lanzamiento de juegos.

---

## 📋 Testing HomePage - Visual

### Estructura Visual ✅
- [ ] Título "BIBLIOTECA DE JUEGOS" en 64pt bold visible
- [ ] Subtítulo "EXPLORA TU COLECCIÓN" en cyan #00D9FF
- [ ] SearchBox con border cyan visible
- [ ] Cards de juegos mostradas horizontalmente
- [ ] Panel de información del juego seleccionado abajo
- [ ] Botones "SELECCIONAR" (cyan) y "VOLVER" (magenta) al pie

### Paleta de Colores ✅
- [ ] Fondo: oscuro profundo (#0a0e27)
- [ ] Cards: azul oscuro (#16213E) con border cyan
- [ ] Cards seleccionadas: border magenta (#FF00FF) más grueso
- [ ] Texto: blanco principal, cyan para detalles
- [ ] Botones: cyan para acción primaria, magenta para secundaria

### Cards de Juegos ✅
- [ ] Cada card muestra imagen de portada
- [ ] Overlay oscuro sobre la imagen
- [ ] Título del juego abajo
- [ ] Fuente del juego (Steam/Epic/Ubisoft) en cyan
- [ ] Texto "PRESIONA A PARA JUGAR" en naranja

---

## 🎮 Testing Navegación con Gamepad

### Inicialización ✅
- [ ] App inicia correctamente
- [ ] HomePage carga con juegos en las cards
- [ ] Primera card recibe foco automáticamente
- [ ] Panel de información muestra detalles del primer juego

### Navegación Horizontal ⬅️ ➡️ ✅
- [ ] Left Stick ⬅️ mueve a la card anterior
- [ ] Left Stick ➡️ mueve a la card siguiente
- [ ] ScrollViewer se desplaza automáticamente para mostrar la card seleccionada
- [ ] No se puede ir más allá de la primera o última card
- [ ] Panel de información se actualiza al cambiar de card

**Pruebas específicas:**
- [ ] Primera card: Left Stick ⬅️ no hace nada (límite)
- [ ] Última card: Left Stick ➡️ no hace nada (límite)
- [ ] Card intermedia: Left Stick ⬅️ ➡️ navega correctamente
- [ ] 5+ cards: Scroll funciona correctamente

### Selección de Juego 🅰️ ✅
- [ ] 🅰️ (A button) lanza el juego seleccionado
- [ ] Se escucha vibración de feedback
- [ ] Se cambia el estado de la máquina de estados a "Launching"
- [ ] Gamepad se desactiva durante el lanzamiento

### Volver 🅱️ ✅
- [ ] 🅰️ + 🅱️ combo o 🅱️ solo vuelve a página anterior
- [ ] El evento `GotFocus` se dispara al cambiar de card

### Menú/Home Button ✅
- [ ] Menu button (START) cierra el juego si está en ejecución
- [ ] Menu button trae la ventana al frente

---

## ⌨️ Testing Navegación con Teclado

### Flechas Directivas ✅
- [ ] ⬅️ Arrow mueve a la card anterior
- [ ] ➡️ Arrow mueve a la card siguiente
- [ ] ⬆️ Arrow no hace nada (sin filas múltiples)
- [ ] ⬇️ Arrow no hace nada (sin filas múltiples)

### Teclas de Acción ✅
- [ ] Enter o Space lanza el juego seleccionado
- [ ] F pone el foco en el SearchBox
- [ ] ESC cierra el SearchBox si tiene foco

### ScrollViewer ✅
- [ ] Mouse wheel desplaza horizontalmente
- [ ] ScrollBar horizontal no es visible (oculto)

---

## 🔍 Testing Búsqueda

### SearchBox Funcionamiento ✅
- [ ] F pone foco en SearchBox
- [ ] Escribir filtra las cards por título
- [ ] Cards se redibujan al filtrar
- [ ] Borrar búsqueda restaura todas las cards
- [ ] Primera card filtrada recibe foco

### Búsqueda Vacía ✅
- [ ] Si no hay resultados, muestra mensaje
- [ ] Si hay resultados, muestra solo esos

---

## 🎮 Testing Lanzamiento de Juegos

### Antes de Lanzar ✅
- [ ] Gamepad polling está activo
- [ ] Cards son focusables
- [ ] Panel de información se actualiza

### Durante Lanzamiento ✅
- [ ] Gamepad se pausa automáticamente (polling stopped)
- [ ] Vibración de feedback (0-200ms)
- [ ] UI congela durante 1-2 segundos
- [ ] Juego se abre correctamente

### Después de Regresar ✅
- [ ] Gamepad se reactiva (polling resumido)
- [ ] HomePage mantiene foco
- [ ] Panel de información se actualiza
- [ ] Puedes lanzar otro juego inmediatamente

---

## 📊 Testing Panel de Información

### Actualización Correcta ✅
- [ ] Al cambiar de card, el panel se actualiza
- [ ] Título del juego es correcto
- [ ] Descripción muestra "Lanzando desde: [Steam/Epic/Ubisoft]"
- [ ] Plataforma es correcta

### Contenido ✅
- [ ] "Selecciona un juego" si no hay juegos
- [ ] Título, descripción y plataforma si hay juego seleccionado

---

## 🔧 Troubleshooting

### Problema: Cards no son focusables
**Solución:**
- Verifica que GameCardStyle tiene `Focusable="True"`
- Verifica que los botones se crean en `RefreshGameCards()`
- Revisa la consola para errores

### Problema: Navegación no responde
**Solución:**
- Verifica que el gamepad está conectado
- Revisa consola para logs de gamepad
- Prueba con teclado (flechas)
- Si teclado no funciona, HomePage no tiene foco

### Problema: ScrollViewer no se desplaza
**Solución:**
- Verifica `AutoScrollToCard()` se llama correctamente
- Verifica que GameCardsPanel tiene margin correcto
- Revisa que la altura de cards es correcta

### Problema: Juego no se lanza
**Solución:**
- Verifica que la BD tiene juegos (revision de discovery)
- Verifica que el juego tiene LaunchUri válido
- Revisa consola para errores de lanzamiento
- Comprueba que ExecutablePath/LaunchUri son correctos

---

## ✅ Checklist Final

- [ ] Compilación sin errores
- [ ] App ejecuta sin crashes
- [ ] HomePage carga correctamente
- [ ] Cards visibles con imágenes
- [ ] Navegación ⬅️ ➡️ funciona con gamepad
- [ ] 🅰️ lanza juego correctamente
- [ ] 🅱️ vuelve atrás
- [ ] Panel de información se actualiza
- [ ] Búsqueda funciona
- [ ] Lanzamiento de juego funciona
- [ ] Regreso después de juego funciona
- [ ] Gamepad polling se pausa/reanuda correctamente
- [ ] Sin errores en consola

---

## 📝 Notas

- Las cards son ahora `Button` en lugar de `Border` para manejar foco
- El `GameCardsPanel` es un `StackPanel` horizontal (permite navegación natural)
- El `ScrollViewer` se desplaza automáticamente al navegar
- El panel de información permite feedback visual inmediato
- Vibración de feedback en lanzamiento (mejorado UX)

