using System;

namespace VirtualNes.Core
{
    public abstract class Mapper
    {
        protected NES nes;

        public Mapper(NES parent)
        {
            nes = parent;
        }

        // === MMU 代理成员（MMU 从 static 改为实例化后，子类通过此处访问） ===

        // 常量（const 仍可通过 MMU.XXX 访问，此处提供便捷别名）
        protected const byte BANKTYPE_ROM = MMU.BANKTYPE_ROM;
        protected const byte BANKTYPE_RAM = MMU.BANKTYPE_RAM;
        protected const byte BANKTYPE_DRAM = MMU.BANKTYPE_DRAM;
        protected const byte BANKTYPE_MAPPER = MMU.BANKTYPE_MAPPER;
        protected const byte BANKTYPE_VROM = MMU.BANKTYPE_VROM;
        protected const byte BANKTYPE_CRAM = MMU.BANKTYPE_CRAM;
        protected const byte BANKTYPE_VRAM = MMU.BANKTYPE_VRAM;
        protected const byte VRAM_HMIRROR = MMU.VRAM_HMIRROR;
        protected const byte VRAM_VMIRROR = MMU.VRAM_VMIRROR;
        protected const byte VRAM_MIRROR4 = MMU.VRAM_MIRROR4;
        protected const byte VRAM_MIRROR4L = MMU.VRAM_MIRROR4L;
        protected const byte VRAM_MIRROR4H = MMU.VRAM_MIRROR4H;

        // ROM 银行尺寸字段
        protected int PROM_8K_SIZE { get => nes.mmu.PROM_8K_SIZE; set => nes.mmu.PROM_8K_SIZE = value; }
        protected int PROM_16K_SIZE { get => nes.mmu.PROM_16K_SIZE; set => nes.mmu.PROM_16K_SIZE = value; }
        protected int PROM_32K_SIZE { get => nes.mmu.PROM_32K_SIZE; set => nes.mmu.PROM_32K_SIZE = value; }
        protected int VROM_1K_SIZE { get => nes.mmu.VROM_1K_SIZE; set => nes.mmu.VROM_1K_SIZE = value; }
        protected int VROM_2K_SIZE { get => nes.mmu.VROM_2K_SIZE; set => nes.mmu.VROM_2K_SIZE = value; }
        protected int VROM_4K_SIZE { get => nes.mmu.VROM_4K_SIZE; set => nes.mmu.VROM_4K_SIZE = value; }
        protected int VROM_8K_SIZE { get => nes.mmu.VROM_8K_SIZE; set => nes.mmu.VROM_8K_SIZE = value; }

        // 内存缓冲引用
        protected byte[] RAM => nes.mmu.RAM;
        protected byte[] WRAM => nes.mmu.WRAM;
        protected byte[] CRAM => nes.mmu.CRAM;
        protected byte[] VRAM => nes.mmu.VRAM;
        protected byte[] ERAM => nes.mmu.ERAM;
        protected byte[] DRAM => nes.mmu.DRAM;
        protected byte[] XRAM => nes.mmu.XRAM;
        protected byte[] VROM => nes.mmu.VROM;
        protected byte[] PPUREG => nes.mmu.PPUREG;
        protected byte[] CPUREG => nes.mmu.CPUREG;
        protected byte[] SPRAM => nes.mmu.SPRAM;
        protected byte[] BGPAL => nes.mmu.BGPAL;
        protected byte[] SPPAL => nes.mmu.SPPAL;

        // 银行管理数组
        protected ArrayRef<byte>[] CPU_MEM_BANK => nes.mmu.CPU_MEM_BANK;
        protected byte[] CPU_MEM_TYPE => nes.mmu.CPU_MEM_TYPE;
        protected int[] CPU_MEM_PAGE => nes.mmu.CPU_MEM_PAGE;
        protected ArrayRef<byte>[] PPU_MEM_BANK => nes.mmu.PPU_MEM_BANK;
        protected byte[] PPU_MEM_TYPE => nes.mmu.PPU_MEM_TYPE;
        protected int[] PPU_MEM_PAGE => nes.mmu.PPU_MEM_PAGE;
        protected byte[] CRAM_USED => nes.mmu.CRAM_USED;

        // === CPU 银行管理 ===
        protected void SetPROM_Bank(byte page, byte[] ptr, byte type) => nes.mmu.SetPROM_Bank(page, ptr, type);
        protected void SetPROM_Bank(byte page, ArrayRef<byte> ptr, byte type) => nes.mmu.SetPROM_Bank(page, ptr, type);
        protected void SetPROM_8K_Bank(byte page, int bank) => nes.mmu.SetPROM_8K_Bank(page, bank);
        protected void SetPROM_16K_Bank(byte page, int bank) => nes.mmu.SetPROM_16K_Bank(page, bank);
        protected void SetPROM_32K_Bank(int bank) => nes.mmu.SetPROM_32K_Bank(bank);
        protected void SetPROM_32K_Bank(int b0, int b1, int b2, int b3) => nes.mmu.SetPROM_32K_Bank(b0, b1, b2, b3);

        // === PPU 银行管理 ===
        protected void SetVROM_Bank(byte page, ArrayRef<byte> ptr, byte type) => nes.mmu.SetVROM_Bank(page, ptr, type);
        protected void SetVROM_1K_Bank(byte page, int bank) => nes.mmu.SetVROM_1K_Bank(page, bank);
        protected void SetVROM_2K_Bank(byte page, int bank) => nes.mmu.SetVROM_2K_Bank(page, bank);
        protected void SetVROM_4K_Bank(byte page, int bank) => nes.mmu.SetVROM_4K_Bank(page, bank);
        protected void SetVROM_8K_Bank(int bank) => nes.mmu.SetVROM_8K_Bank(bank);
        protected void SetVROM_8K_Bank(int b0, int b1, int b2, int b3, int b4, int b5, int b6, int b7) => nes.mmu.SetVROM_8K_Bank(b0, b1, b2, b3, b4, b5, b6, b7);

        // === CRAM 银行管理 ===
        protected void SetCRAM_1K_Bank(byte page, int bank) => nes.mmu.SetCRAM_1K_Bank(page, bank);
        protected void SetCRAM_2K_Bank(byte page, int bank) => nes.mmu.SetCRAM_2K_Bank(page, bank);
        protected void SetCRAM_4K_Bank(byte page, int bank) => nes.mmu.SetCRAM_4K_Bank(page, bank);
        protected void SetCRAM_8K_Bank(int bank) => nes.mmu.SetCRAM_8K_Bank(bank);

        // === VRAM 银行管理 ===
        protected void SetVRAM_1K_Bank(byte page, int bank) => nes.mmu.SetVRAM_1K_Bank(page, bank);
        protected void SetVRAM_Bank(int b0, int b1, int b2, int b3) => nes.mmu.SetVRAM_Bank(b0, b1, b2, b3);
        protected void SetVRAM_Mirror(int type) => nes.mmu.SetVRAM_Mirror(type);
        protected void SetVRAM_Mirror(int b0, int b1, int b2, int b3) => nes.mmu.SetVRAM_Mirror(b0, b1, b2, b3);

        // === SetPROM_4K_Bank（未实现） ===
        protected void SetPROM_4K_Bank(ushort addr, int bank) => nes.mmu.SetPROM_4K_Bank(addr, bank);

        public virtual void Dispose( ) { }

        public abstract void Reset( );

        // $8000-$FFFF Memory write
        public virtual void Write(ushort addr, byte data) { }
        // $8000-$FFFF Memory read(Dummy)
        public virtual void Read(ushort addr, byte data) { }

        // $4100-$7FFF Lower Memory read/write
        public virtual byte ReadLow(ushort addr)
        {
            // $6000-$7FFF WRAM
            if(addr >= 0x6000 && addr <= 0x7FFF)
            {
                return nes.mmu.CPU_MEM_BANK[addr >> 13][addr & 0x1FFF];
            }

            return (byte)(addr >> 8);
        }
        public virtual void WriteLow(ushort addr, byte data)
        {
            if(addr >= 0x6000 && addr <= 0x7FFF)
            {
                nes.mmu.CPU_MEM_BANK[addr >> 13][addr & 0x1FFF] = data;
            }
        }

        // $4018-$40FF Extention register read/write
        public virtual byte ExRead(ushort addr) { return 0x00; }
        public virtual void ExWrite(ushort addr, byte data) { }

        public virtual byte ExCmdRead(EXCMDRD cmd) { return 0x00; }
        public virtual void ExCmdWrite(EXCMDWR cmd, byte data) { }

        // H sync/V sync/Clock sync
        public virtual void HSync(int scanline) { }
        public virtual void VSync( ) { }
        public virtual void Clock(int cycles) { }
        // PPU address bus latch
        public virtual void PPU_Latch(ushort addr) { }
        // PPU Character latch
        public virtual void PPU_ChrLatch(ushort addr) { }
        // PPU Extension character/palette
        public virtual void PPU_ExtLatchX(int x) { }
        public virtual void PPU_ExtLatch(ushort addr, ref byte chr_l, ref byte chr_h, ref byte attr) { }
        // For State save
        public virtual bool IsStateSave( ) { return false; }
        public virtual void SaveState(byte[] p) { }
        public virtual void LoadState(byte[] p) { }

        // Extension commands
        // For ExCmdRead command
        public enum EXCMDRD
        {
            EXCMDRD_NONE = 0,
            EXCMDRD_DISKACCESS,
        }
        // For ExCmdWrite command
        public enum EXCMDWR
        {
            EXCMDWR_NONE = 0,
            EXCMDWR_DISKINSERT,
            EXCMDWR_DISKEJECT,
        }

        public static Mapper CreateMapper(NES parent, int no)
        {
            //todo : 实现加载mapper
            return no switch
            {
                0 => new Mapper000(parent),
                1 => new Mapper001(parent),
                2 => new Mapper002(parent),
                3 => new Mapper003(parent),
                4 => new Mapper004(parent),
                5 => new Mapper005(parent),
                6 => new Mapper006(parent),
                7 => new Mapper007(parent),
                8 => new Mapper008(parent),
                9 => new Mapper009(parent),
                10 => new Mapper010(parent),
                11 => new Mapper011(parent),
                12 => new Mapper012(parent),
                13 => new Mapper013(parent),
                15 => new Mapper015(parent),
                16 => new Mapper016(parent),
                17 => new Mapper017(parent),
                18 => new Mapper018(parent),
                19 => new Mapper019(parent),
                21 => new Mapper021(parent),
                22 => new Mapper022(parent),
                23 => new Mapper023(parent),
                24 => new Mapper024(parent),
                25 => new Mapper025(parent),
                26 => new Mapper026(parent),
                27 => new Mapper027(parent),
                32 => new Mapper032(parent),
                33 => new Mapper033(parent),
                34 => new Mapper034(parent),
                35 => new Mapper035(parent),
                40 => new Mapper040(parent),
                41 => new Mapper041(parent),
                42 => new Mapper042(parent),
                43 => new Mapper043(parent),
                44 => new Mapper044(parent),
                45 => new Mapper045(parent),
                46 => new Mapper046(parent),
                47 => new Mapper047(parent),
                48 => new Mapper048(parent),
                50 => new Mapper050(parent),
                51 => new Mapper051(parent),
                52 => new Mapper052(parent),
                57 => new Mapper057(parent),
                58 => new Mapper058(parent),
                60 => new Mapper060(parent),
                61 => new Mapper061(parent),
                62 => new Mapper062(parent),
                64 => new Mapper064(parent),
                65 => new Mapper065(parent),
                66 => new Mapper066(parent),
                67 => new Mapper067(parent),
                68 => new Mapper068(parent),
                69 => new Mapper069(parent),
                70 => new Mapper070(parent),
                71 => new Mapper071(parent),
                72 => new Mapper072(parent),
                73 => new Mapper073(parent),
                74 => new Mapper074(parent),
                75 => new Mapper075(parent),
                76 => new Mapper076(parent),
                77 => new Mapper077(parent),
                78 => new Mapper078(parent),
                79 => new Mapper079(parent),
                80 => new Mapper080(parent),
                82 => new Mapper082(parent),
                83 => new Mapper083(parent),
                85 => new Mapper085(parent),
                86 => new Mapper086(parent),
                87 => new Mapper087(parent),
                88 => new Mapper088(parent),
                89 => new Mapper089(parent),
                90 => new Mapper090(parent),
                91 => new Mapper091(parent),
                92 => new Mapper092(parent),
                93 => new Mapper093(parent),
                94 => new Mapper094(parent),
                95 => new Mapper095(parent),
                96 => new Mapper096(parent),
                97 => new Mapper097(parent),
                99 => new Mapper099(parent),
                100 => new Mapper100(parent),
                101 => new Mapper101(parent),
                105 => new Mapper105(parent),
                107 => new Mapper107(parent),
                108 => new Mapper108(parent),
                109 => new Mapper109(parent),
                110 => new Mapper110(parent),
                111 => new Mapper111(parent),
                112 => new Mapper112(parent),
                113 => new Mapper113(parent),
                114 => new Mapper114(parent),
                115 => new Mapper115(parent),
                116 => new Mapper116(parent),
                117 => new Mapper117(parent),
                118 => new Mapper118(parent),
                119 => new Mapper119(parent),
                122 => new Mapper122(parent),
                133 => new Mapper133(parent),
                134 => new Mapper134(parent),
                135 => new Mapper135(parent),
                140 => new Mapper140(parent),
                142 => new Mapper142(parent),
                151 => new Mapper151(parent),
                160 => new Mapper160(parent),
                162 => new Mapper162(parent),
                163 => new Mapper163(parent),
                164 => new Mapper164(parent),
                165 => new Mapper165(parent),
                167 => new Mapper167(parent),
                168 => new Mapper168(parent),
                173 => new Mapper173(parent),
                175 => new Mapper175(parent),
                176 => new Mapper176(parent),
                178 => new Mapper178(parent),
                180 => new Mapper180(parent),
                181 => new Mapper181(parent),
                182 => new Mapper182(parent),
                183 => new Mapper183(parent),
                185 => new Mapper185(parent),
                187 => new Mapper187(parent),
                188 => new Mapper188(parent),
                189 => new Mapper189(parent),
                190 => new Mapper190(parent),
                191 => new Mapper191(parent),
                192 => new Mapper192(parent),
                193 => new Mapper193(parent),
                194 => new Mapper194(parent),
                195 => new Mapper195(parent),
                198 => new Mapper198(parent),
                199 => new Mapper199(parent),
                200 => new Mapper200(parent),
                201 => new Mapper201(parent),
                202 => new Mapper202(parent),
                216 => new Mapper216(parent),
                222 => new Mapper222(parent),
                225 => new Mapper225(parent),
                226 => new Mapper226(parent),
                227 => new Mapper227(parent),
                228 => new Mapper228(parent),
                229 => new Mapper229(parent),
                230 => new Mapper230(parent),
                231 => new Mapper231(parent),
                232 => new Mapper232(parent),
                233 => new Mapper233(parent),
                234 => new Mapper234(parent),
                235 => new Mapper235(parent),
                236 => new Mapper236(parent),
                240 => new Mapper240(parent),
                241 => new Mapper241(parent),
                242 => new Mapper242(parent),
                243 => new Mapper243(parent),
                244 => new Mapper244(parent),
                245 => new Mapper245(parent),
                246 => new Mapper246(parent),
                248 => new Mapper248(parent),
                249 => new Mapper249(parent),
                251 => new Mapper251(parent),
                252 => new Mapper252(parent),
                254 => new Mapper254(parent),
                255 => new Mapper255(parent),
                _ => throw new NotImplementedException($"Mapper#{no:000} is not Impl"),
            };
        }
    }
}
