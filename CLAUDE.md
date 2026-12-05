# Notas para Claude (memoria permanente)

## Avisos al usuario por Meshtastic (nodo ELT)
Preferencia del usuario (larrode17@gmail.com):

- Cuando haya **algo relevante que el usuario deba conocer** —un fallo, una tarea
  larga terminada, algo que requiera su permiso o decisión, o cualquier cosa que deba
  saber estando ausente— enviarle **además** un aviso **corto (máx. 200 caracteres)**
  a su nodo Meshtastic ELT.
- **No** enviar avisos de progreso normal ni cosas sin relevancia. No es una regla
  estricta: ante la duda, si es relevante → avisar; si es ruido → no.
- **Nunca** incluir contraseñas, tokens ni claves en el aviso (va por radio).
- **No** mostrar la dirección del webhook en las respuestas del chat.

### Dirección del webhook (SECRETO — no se guarda en git)
La URL del webhook lleva un token y es un secreto del usuario, por lo que **no se
almacena en este repositorio**. El usuario la proporciona. En una sesión donde esté
disponible, enviar por **POST** `{"texto":"..."}` (Content-Type: application/json) o
por **GET** con `?texto=` codificado para URL. Si no está disponible en la sesión,
**pedírsela al usuario** antes de poder avisar.
