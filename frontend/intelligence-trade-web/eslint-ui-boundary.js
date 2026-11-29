import { realpathSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const uiRoot = path.join(realpathSync(fileURLToPath(new URL('.', import.meta.url))), 'src', 'ui');
const uiPackages = new Set(['react', 'react/jsx-runtime', '@mantine/core', '@mantine/hooks']);
const testPackages = new Set([
  'vitest', '@testing-library/react', '@testing-library/user-event', '@testing-library/jest-dom/vitest',
]);
const testFile = /\.test\.tsx?$/u;
const moduleFile = /\.tsx?$/u;
// Include competing Vite targets even though the UI policy only accepts TS(X).
const viteExtensions = ['.mjs', '.js', '.mts', '.ts', '.jsx', '.tsx', '.json'];
const viteSourceExtensions = new Map([
  ['.js', ['.ts', '.tsx']], ['.jsx', ['.tsx']], ['.mjs', ['.mts']], ['.cjs', ['.cts']],
]);
const networkApis = new Set(['fetch', 'XMLHttpRequest', 'WebSocket', 'EventSource', 'WebTransport', 'sendBeacon']);
const globalObjects = new Set(['window', 'self', 'globalThis', 'navigator']);
const vitestLoaders = new Set(['importActual', 'importMock', 'mock', 'doMock']);

function propertyName(node, key = node.property) {
  if (!node.computed && key.type === 'Identifier') return key.name;
  if (key.type === 'TemplateLiteral' && key.expressions.length === 0) return key.quasis[0].value.cooked;
  return key.value;
}

function scopeVariable(source, node) {
  for (let scope = source.getScope(node); scope; scope = scope.upper) {
    const variable = scope.set.get(node.name);
    if (variable) return variable;
  }
  return undefined;
}

function resolveUiModule(specifier, filename) {
  const requested = path.resolve(path.dirname(filename), specifier);
  const isDirectory = statSync(requested, { throwIfNoEntry: false })?.isDirectory();
  if (isDirectory &&
      statSync(path.join(requested, 'package.json'), { throwIfNoEntry: false })) return null;

  const candidates = [requested];
  const outputExtension = path.extname(requested);
  for (const sourceExtension of viteSourceExtensions.get(outputExtension) ?? []) {
    candidates.push(`${requested.slice(0, -outputExtension.length)}${sourceExtension}`);
  }
  for (const extension of viteExtensions) {
    candidates.push(`${requested}${extension}`);
    if (isDirectory) candidates.push(path.join(requested, `index${extension}`));
  }
  const matches = candidates.filter((candidate) => statSync(candidate, { throwIfNoEntry: false })?.isFile());
  if (matches.length !== 1 || !moduleFile.test(matches[0])) return null;

  const target = realpathSync(matches[0]);
  const relative = path.relative(uiRoot, target);
  if (relative === '..' || relative.startsWith(`..${path.sep}`) || path.isAbsolute(relative)) return null;
  return moduleFile.test(target) ? target : null;
}

export const uiBoundary = {
  meta: {
    type: 'problem',
    schema: [],
    messages: {
      dependency: 'Зависимость «{{specifier}}» выходит за границу src/ui/.',
      dynamic: 'Динамическая загрузка модулей в src/ui/ запрещена.',
      network: 'Сетевые операции в src/ui/ запрещены. Передайте данные через props или композицию.',
      vitest: 'Используйте прямой вызов загрузчика на именованном импорте vi со строковым путём.',
    },
  },
  create(context) {
    const source = context.sourceCode;
    const isTest = testFile.test(context.filename);
    const viImports = [];

    function checkDependency(specifier) {
      if (!specifier) return;
      const name = specifier.value;
      if (uiPackages.has(name) || (isTest && testPackages.has(name))) return;

      if (typeof name === 'string' && (name.startsWith('./') || name.startsWith('../')) && !/[\\?#\u0000]/u.test(name)) {
        const target = resolveUiModule(name, context.filename);
        if (target && (isTest || !testFile.test(target))) return;
      }
      context.report({ node: specifier, messageId: 'dependency', data: { specifier: String(name) } });
    }

    function reportDynamic(node) {
      context.report({ node, messageId: 'dynamic' });
    }

    function reportNetwork(node) {
      context.report({ node, messageId: 'network' });
    }

    function isGlobalObject(node) {
      if (node?.type === 'Identifier') {
        return globalObjects.has(node.name) && !scopeVariable(source, node)?.defs.length;
      }
      return node?.type === 'MemberExpression' && globalObjects.has(propertyName(node)) && isGlobalObject(node.object);
    }

    function checkVitestReference(reference) {
      const node = reference.identifier;
      const member = node.parent;
      if (member.type === 'MemberExpression' && member.object === node && !member.computed) {
        if (!vitestLoaders.has(member.property.name)) return;
        const call = member.parent;
        if (call.type === 'CallExpression' && call.callee === member &&
            call.arguments[0]?.type === 'Literal' && typeof call.arguments[0].value === 'string') {
          checkDependency(call.arguments[0]);
          return;
        }
      }
      context.report({ node, messageId: 'vitest' });
    }

    function checkExports(node) {
      checkDependency(node.source);
      if (node.source?.value === 'vitest') {
        context.report({ node, messageId: 'vitest' });
      }
    }

    return {
      ImportDeclaration(node) {
        checkDependency(node.source);
        if (node.source.value !== 'vitest' || !isTest) return;
        for (const specifier of node.specifiers) {
          const imported = specifier.imported?.name ?? specifier.imported?.value;
          if (specifier.type !== 'ImportSpecifier' || imported === 'vitest') {
            context.report({ node: specifier, messageId: 'vitest' });
          } else if (imported === 'vi') {
            if (specifier.local.name === 'vi') viImports.push(specifier);
            else context.report({ node: specifier, messageId: 'vitest' });
          }
        }
      },
      ExportNamedDeclaration: checkExports,
      ExportAllDeclaration: checkExports,
      TSImportType(node) {
        checkDependency(node.source);
      },
      ImportExpression: reportDynamic,
      TSExternalModuleReference: reportDynamic,
      MemberExpression(node) {
        const name = propertyName(node);
        if (node.object.type === 'MetaProperty' && node.object.meta.name === 'import' && name === 'glob') {
          reportDynamic(node);
        }
        if (isGlobalObject(node.object)) {
          if (networkApis.has(name)) reportNetwork(node);
          if (name === 'require') reportDynamic(node);
        }
      },
      'VariableDeclarator[id.type="ObjectPattern"], AssignmentExpression[left.type="ObjectPattern"]'(node) {
        const pattern = node.id ?? node.left;
        if (!isGlobalObject(node.init ?? node.right)) return;
        for (const property of pattern.properties) {
          if (property.type !== 'Property') continue;
          const name = propertyName(property, property.key);
          if (networkApis.has(name)) reportNetwork(property);
          if (name === 'require') reportDynamic(property);
        }
      },
      'Program:exit'() {
        for (const specifier of viImports) {
          for (const reference of source.getDeclaredVariables(specifier)[0].references) checkVitestReference(reference);
        }
        for (const scope of source.scopeManager.scopes) {
          for (const reference of scope.references) {
            if (reference.resolved?.defs.length || reference.isValueReference === false) continue;
            const node = reference.identifier;
            if (networkApis.has(node.name)) reportNetwork(node);
            if (node.name === 'require') reportDynamic(node);
          }
        }
      },
    };
  },
};
