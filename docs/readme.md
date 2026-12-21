# Categorizador de gastos con LLMs (borrador)

## 1. El problema

Uso un modelo de lenguaje para categorizar gastos bancarios. Cada gasto tiene la fecha, el comercio donde se hizo y el importe, y el modelo debe asignarle una categoría de una lista predefinida.

## 2. La pila

- .NET y Microsoft.Extensions.AI
- Ollama (modelos locales `qwen2.5:3b` y `qwen2.5:7b`)
- pandas, para el análisis de resultados
- OpenTelemetry y el dashboard de Aspire, para la observabilidad

## 3. La evolución, en números

| Paso | Modelo | Prompt | Precisión en test |
| --- | --- | --- | --- |
| Línea base | qwen2.5:3b | V0Base | 32% |
| Contexto en el prompt | qwen2.5:3b | V1Definiciones / V2Comercios | 58% |
| Modelo más grande | qwen2.5:7b | V1Definiciones | 68% |

En el primer intento, con `qwen2.5:3b`, el modelo acertaba un 32% de los casos. Añadir contexto al prompt, ya fuera la definición de cada categoría o una lista de comercios conocidos, subió la tasa de acierto al 58%. Las dos versiones acertaron exactamente los mismos gastos.

Con `qwen2.5:7b`, la tasa de acierto subió al 68%. Lo atribuyo a que el modelo más grande tiene más conocimiento del mundo.

## 4. Cómo se midió

- **Conjuntos de desarrollo y de test separados**, para que el modelo no apruebe copiando: las pistas del prompt salen solo de los gastos de desarrollo.
- **Un CSV por ejecución**, con la categoría, la confianza, los tokens y el tiempo de cada gasto.
- **Versionado de prompts:** cada versión (V0Base, V1Definiciones, V2Comercios) queda registrada en el nombre del archivo de resultados y en una columna del CSV, para poder comparar versiones en el notebook de pandas.

## 5. Lecciones

- El formato y la precisión son problemas distintos: structured output arregló el primero, no el segundo.
- Hay que comprobar que un cambio llega al modelo antes de concluir que no funciona.
- Una sola ejecución puede engañar; las conclusiones necesitan repetirse.
- Lo determinista (como "¿supera los 100 €?") va mejor en código que en el modelo.
- Un modelo más grande acertó más, pero no sé si es más lento: los tiempos no eran comparables, porque corrieron en máquinas distintas.

## 6. Lo que no se resolvió

Siguen fallando comercios con nombres típicamente locales, como Kruidvat o Mobile Vikings, que el modelo no sabe reconocer. El modelo de 7B arregló algunos (Luminus, Water-link), lo que confirma que el problema es de conocimiento. El siguiente paso natural sería darle esa información desde fuera.