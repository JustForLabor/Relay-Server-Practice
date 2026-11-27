#!/usr/bin/env python3
"""서버 코어와 게임 모듈의 경계 검사 (docs/adr/0002-game-interface.md).

규칙
1. game_api.h는 표준 헤더만 include한다. 코어와 게임이 함께 보는 유일한 약속이다.
2. 게임 모듈(server/src/games/ 아래)은 game_api.h와 games/ 안의 헤더, 표준 헤더만 include한다.
   상대 경로로 코어 헤더("../conn.h")를 끌어오는 것도 막는다.
3. 코어(server/src/ 바로 아래)는 games/ 아래 파일을 include하지 않는다.
4. 코어는 게임 헤더가 내놓는 이름(pong_game, PONG_SETTINGS_LEN 같은)을 쓰지 않는다.
   구체 게임은 game_api.h의 game_registry로만 안다.

사용: python3 tools/check_layers.py [server/src 경로]. 위반이 있으면 목록을 찍고 1로 끝난다.
"""
import pathlib
import re
import sys

INCLUDE = re.compile(r'^\s*#\s*include\s*([<"])([^>"]+)[>"]', re.M)
IDENT = re.compile(r'\b[A-Za-z_]\w*\b')
# 헤더가 내놓는 이름: 매크로, 함수, extern 변수, typedef · struct · enum 이름, enum 상수.
EXPORTED = [
    re.compile(r'#\s*define\s+([A-Za-z_]\w*)'),
    re.compile(r'\b([A-Za-z_]\w*)\s*\('),
    re.compile(r'\bextern\b[^;]*?\b([A-Za-z_]\w*)\s*(?:\[[^\]]*\])?\s*;'),
    re.compile(r'\}\s*([A-Za-z_]\w*)\s*;'),
    re.compile(r'\b(?:struct|enum|union)\s+([A-Za-z_]\w*)'),
    re.compile(r'\btypedef\b[^;{]*?\b([A-Za-z_]\w*)\s*;'),
]
ENUM_BODY = re.compile(r'\benum\b[^{;]*\{([^}]*)\}', re.S)
ENUM_CONST = re.compile(r'(?:^|,)\s*([A-Za-z_]\w*)')
COMMENT = re.compile(r'/\*.*?\*/|//[^\n]*', re.S)
STRING = re.compile(r'"(?:\\.|[^"\\])*"')
STD_HEADERS = {
    'assert.h', 'ctype.h', 'errno.h', 'inttypes.h', 'limits.h', 'stdarg.h', 'stdbool.h',
    'stddef.h', 'stdint.h', 'stdio.h', 'stdlib.h', 'string.h', 'math.h',
}
C_WORDS = {
    'auto', 'break', 'case', 'char', 'const', 'continue', 'default', 'define', 'do', 'double',
    'else', 'endif', 'enum', 'extern', 'float', 'for', 'goto', 'if', 'ifndef', 'ifdef', 'include',
    'inline', 'int', 'long', 'register', 'restrict', 'return', 'short', 'signed', 'sizeof', 'static',
    'struct', 'switch', 'typedef', 'union', 'unsigned', 'void', 'volatile', 'while', 'bool', 'true',
    'false', 'NULL', 'size_t', 'uint8_t', 'uint16_t', 'uint32_t', 'uint64_t', 'int8_t', 'int16_t',
    'int32_t', 'int64_t', 'h', 'pragma', 'once', 'defined',
}


def code_only(text):
    return STRING.sub('""', COMMENT.sub(' ', text))


def check(src):
    games_dir = src / 'games'
    api = src / 'game_api.h'
    problems = []

    for kind, name in INCLUDE.findall(api.read_text(encoding='utf-8')):
        if kind == '"' or name not in STD_HEADERS:
            problems.append(f'{api}: game_api.h는 표준 헤더만 include한다: {name}')

    game_files = sorted(p for p in games_dir.rglob('*') if p.suffix in ('.c', '.h'))
    for f in game_files:
        for kind, name in INCLUDE.findall(f.read_text(encoding='utf-8')):
            if kind == '<':
                if name not in STD_HEADERS:
                    problems.append(f'{f}: 게임 모듈의 비표준 헤더: <{name}>')
                continue
            target = (f.parent / name).resolve()
            if target != api.resolve() and games_dir.resolve() not in target.parents:
                problems.append(f'{f}: 게임 모듈이 코어 헤더를 include함: "{name}"')

    api_names = set(IDENT.findall(code_only(api.read_text(encoding='utf-8'))))
    game_names = set()
    for h in (p for p in game_files if p.suffix == '.h'):
        code = code_only(h.read_text(encoding='utf-8'))
        for pattern in EXPORTED:
            game_names |= set(pattern.findall(code))
        for body in ENUM_BODY.findall(code):
            game_names |= set(ENUM_CONST.findall(body))
    game_names -= api_names | C_WORDS

    core_files = sorted(p for p in src.iterdir() if p.suffix in ('.c', '.h'))
    for f in core_files:
        text = f.read_text(encoding='utf-8')
        for kind, name in INCLUDE.findall(text):
            if kind == '"' and (name.startswith('games/') or '/games/' in name):
                problems.append(f'{f}: 코어가 게임 모듈 헤더를 include함: "{name}"')
        used = sorted(set(IDENT.findall(code_only(text))) & game_names)
        if used:
            problems.append(f'{f}: 코어가 게임 모듈의 이름을 씀: {", ".join(used)}')
    return problems, len(core_files), len(game_files)


def main():
    src = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else 'server/src')
    problems, cores, games = check(src)
    for p in problems:
        print(p)
    print(f'check_layers: core {cores} files, games {games} files, {len(problems)} violations')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
